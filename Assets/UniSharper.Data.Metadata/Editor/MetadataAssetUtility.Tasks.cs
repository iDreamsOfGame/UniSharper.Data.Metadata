// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Emit;
using System.Threading.Tasks;
using ReSharp.Data.IBoxDB;
using ReSharp.Extensions;
using UniSharper.Data.Metadata;
using UniSharper.Data.Metadata.Providers;
using UnityEditor;

namespace UniSharperEditor.Data.Metadata
{
    /// <summary>
    /// The background threading part of <see cref="MetadataAssetUtility"/>. The heavy Unity-free
    /// build work (Excel parsing, entity data conversion and database writing) runs on background
    /// threads started in this part; the main thread coroutine only polls the buffered progress
    /// each frame, so the editor stays responsive and the build is not throttled by the editor
    /// frame rate.
    /// </summary>
    internal static partial class MetadataAssetUtility
    {
        /// <summary>
        /// Creates metadata database files step by step. The heavy Unity-free work (Excel parsing,
        /// entity data conversion and database writing) runs on background threads; the main thread
        /// coroutine only polls the buffered progress each frame, so the editor stays responsive
        /// and the build is not throttled by the editor frame rate. The result is reported through
        /// <paramref name="onCompleted"/> when all steps are done.
        /// </summary>
        internal static IEnumerator CreateMetadataDatabaseFiles(Action<string, float> onProgress, Action<bool> onCompleted)
        {
            var settings = MetadataAssetSettings.Load(true);
            MetadataAssetSettings.CreateMetadataPersistentStoreFolder(settings);
            DeleteTempDbFiles();

            var excelFilesFolderPath = MetadataAssetSettings.ExcelWorkbookFilesFolderPath;
            if (string.IsNullOrEmpty(excelFilesFolderPath) || !Directory.Exists(excelFilesFolderPath))
            {
                onCompleted?.Invoke(false);
                yield break;
            }

            FindChangedExcelWorkbookFiles(settings, out var addedExcelFiles, out var updatedExcelFiles, out var deletedExcelFiles);

            // Try to delete redundant metadata database files.
            TryDeleteMetadataDatabaseFiles(settings);

            var dbFolderPath = EditorPath.GetFullPath(settings.MetadataPersistentStorePath);

            // Load all Excel workbook files on a background thread. The wait loop must be inlined
            // in this coroutine: the build steps are driven by manual MoveNext calls which do not
            // expand nested iterators like the Unity coroutine scheduler does.
            var loadJob = BackgroundJob<List<ExcelFileGroup>>.Start(progress => LoadExcelFileGroups(excelFilesFolderPath, progress));
            var reportedPercent = -1;
            while (!loadJob.IsCompleted)
            {
                ReportJobProgress(loadJob, onProgress, ref reportedPercent);
                yield return null;
            }

            if (loadJob.Error != null)
                throw loadJob.Error;

            var groups = loadJob.Result;
            if (groups.Count == 0)
            {
                AssetDatabase.Refresh();
                onCompleted?.Invoke(true);
                yield break;
            }

            // Capture the settings-derived values on the main thread, the background threads
            // must not touch the ScriptableObject settings.
            var wrapContext = CreateDatabaseWrapContext(settings);
            var moduleBuilder = MetadataEntityTypeFactory.CreateModuleBuilder();

            var result = false;
            foreach (var group in groups)
            {
                onProgress?.Invoke($"Creating Database File for Entity {group.EntityName}...", (float)group.Index / groups.Count);

                var updateDatabaseFile = IsGroupDirty(group, addedExcelFiles, updatedExcelFiles, deletedExcelFiles);
                var options = settings.CreateExcelDataParseOptions();

                string writtenFilePath;
                if (updateDatabaseFile)
                {
                    var job = BackgroundJob<string>.Start(progress => GenerateEntityDatabaseFile(options, group, moduleBuilder, dbFolderPath, wrapContext, groups.Count, progress));
                    var entityReportedPercent = -1;
                    while (!job.IsCompleted)
                    {
                        ReportJobProgress(job, onProgress, ref entityReportedPercent);
                        yield return null;
                    }

                    if (job.Error != null)
                        throw job.Error;

                    writtenFilePath = job.Result;
                }
                else
                {
                    // Unchanged entity: only the structure rows are parsed for the config record,
                    // the full data parsing and the dynamic entity type creation are skipped.
                    var rawInfoList = CreateMetadataEntityRawInfoList(options, group.StructureFileName, group.Tables[0]);
                    WriteEntityConfigRecord(MetadataManager.GetRealTableName(group.EntityName), rawInfoList[0].PropertyName);
                    writtenFilePath = null;
                }

                result = true;
                AddPendingAssetImport(writtenFilePath);

                onProgress?.Invoke($"Creating Database File for Entity {group.EntityName}...", (float)(group.Index + 1) / groups.Count);

                // Yield the frame so the editor window can repaint the progress display.
                yield return null;
            }

            // Copy MetadataEntityDBConfig database file.
            if (result && (addedExcelFiles.Count > 0 || deletedExcelFiles.Count > 0))
            {
                AddPendingAssetImport(CopyDatabaseFileBytes(dbFolderPath, MetadataEntityDBConfig.DatabaseLocalAddress, null, wrapContext));
            }

            // Import all the written asset files together at the end of the build.
            ImportPendingAssets();
            onCompleted?.Invoke(result);
        }

        /// <summary>
        /// Adds the asset path of a written file into the pending import list, so the file is
        /// imported by one <see cref="AssetDatabase.Refresh"/> at the end of the build.
        /// </summary>
        private static void AddPendingAssetImport(string destFilePath)
        {
            if (string.IsNullOrEmpty(destFilePath))
                return;

            PendingAssetImportPaths.Add(EditorPath.GetAssetPath(destFilePath));
        }

        /// <summary>
        /// Creates the database wrap context by reading the settings on the main thread, so the
        /// background generation thread does not need to touch the ScriptableObject settings.
        /// </summary>
        private static DatabaseWrapContext CreateDatabaseWrapContext(MetadataAssetSettings settings)
        {
            return new DatabaseWrapContext(settings.ShouldEncryptDatabase,
                settings.ShouldCompressDatabase,
                GetDatabaseCryptoProvider(settings),
                GetDatabaseCompressionProvider(settings));
        }

        /// <summary>
        /// Generates one metadata entity database file from the Excel tables of the specified
        /// group. The method touches no Unity API, so it can run on a background thread; the
        /// progress reports are buffered by the background job and replayed by the main thread.
        /// </summary>
        /// <returns>
        /// The destination file path if the database file has been written, or <c>null</c> when
        /// the generated content is identical to the existing file.
        /// </returns>
        private static string GenerateEntityDatabaseFile(ExcelDataParseOptions options,
            ExcelFileGroup group,
            ModuleBuilder moduleBuilder,
            string dbFolderPath,
            DatabaseWrapContext wrapContext,
            int groupCount,
            Action<string, float> onProgress)
        {
            var rawInfoList = CreateMetadataEntityRawInfoList(options, group.StructureFileName, group.Tables);
            var entityType = MetadataEntityTypeFactory.CreateEntityType(moduleBuilder, group.EntityName, rawInfoList);
            var entityDataList = CreateEntityDataList(options, group.Tables, entityType, rawInfoList, group.StructureFileName);

            var entityName = MetadataManager.GetRealTableName(group.EntityName);
            var tablePrimaryKey = rawInfoList[0].PropertyName;
            var dbLocalAddress = group.Index + 2L;

            // Write the entity config record into the config database.
            WriteEntityConfigRecord(entityName, tablePrimaryKey);

            // Write the entity data into the entity database.
            using (var dataDBAdapter = new IBoxDBAdapter(TempFolderPath, dbLocalAddress))
            {
                EnsureTableMethod.MakeGenericMethod(entityType).Invoke(dataDBAdapter, new object[] { entityName, tablePrimaryKey });
                dataDBAdapter.Open();

                var insert = GetInsertDelegate(entityType);
                var reportedPercent = -1;
                for (var i = 0; i < entityDataList.Count; i++)
                {
                    var data = entityDataList[i];
                    if (!insert(dataDBAdapter, entityName, data))
                        Debugger.LogWarning($"Can not write metadata ({data}) into database file: {group.EntityName}!");

                    // Report progress only when the overall percentage changes to avoid replaying
                    // the buffered progress for every single row.
                    if (onProgress != null)
                    {
                        var overallProgress = (group.Index + (i + 1) / (float)entityDataList.Count) / groupCount;
                        var percent = (int)(overallProgress * 100f);
                        if (percent != reportedPercent)
                        {
                            reportedPercent = percent;
                            onProgress($"Writing Data into Database for Entity {group.EntityName}...", overallProgress);
                        }
                    }
                }
            }

            // Copy metadata entity database file into the persistent store folder.
            return CopyDatabaseFileBytes(dbFolderPath, dbLocalAddress, group.EntityName, wrapContext);
        }

        /// <summary>
        /// Writes the config record of the specified entity into the config database file.
        /// </summary>
        private static void WriteEntityConfigRecord(string entityName, string tablePrimaryKey)
        {
            using var dbAdapter = new IBoxDBAdapter(TempFolderPath, MetadataEntityDBConfig.DatabaseLocalAddress);
            dbAdapter.EnsureTable<MetadataEntityDBConfig>(nameof(MetadataEntityDBConfig), MetadataEntityDBConfig.TablePrimaryKey);
            dbAdapter.Open();

            if (!dbAdapter.Insert(new MetadataEntityDBConfig(entityName, tablePrimaryKey)))
                Debugger.LogWarning($"Can not write config record for entity '{entityName}' into database file!");
        }

        /// <summary>
        /// Copies the generated temporary database file into the persistent store folder, with the
        /// database header normalized and the database data wrapped (encrypted/compressed). The
        /// method touches no Unity API, so it can run on a background thread.
        /// </summary>
        /// <returns>
        /// The destination file path if the database file has been written, or <c>null</c> when
        /// the generated content is identical to the existing file.
        /// </returns>
        private static string CopyDatabaseFileBytes(string dbFolderPath,
            long dbLocalAddress,
            string entityName,
            DatabaseWrapContext wrapContext)
        {
            var sourceFilePath = PathUtility.UnifyToAltDirectorySeparatorChar(Path.Combine(TempFolderPath, $"db{dbLocalAddress}.box"));
            var isEntityDatabase = dbLocalAddress > 1;
            var newFileName = isEntityDatabase
                ? $"{entityName}{DatabaseAssetFileExtension}"
                : $"{nameof(MetadataEntityDBConfig)}{DatabaseAssetFileExtension}";
            var destFilePath = PathUtility.UnifyToAltDirectorySeparatorChar(Path.Combine(dbFolderPath, newFileName));
            var creatorKey = isEntityDatabase ? entityName : nameof(MetadataEntityDBConfig);

            var rawData = File.ReadAllBytes(sourceFilePath);
            NormalizeDatabaseHeaderCreator(rawData, creatorKey);
            var outputData = WrapDatabaseData(wrapContext, rawData);

            // Skip writing and importing when the generated content is identical to the existing file.
            if (File.Exists(destFilePath) && BytesEqual(File.ReadAllBytes(destFilePath), outputData))
                return null;

            File.WriteAllBytes(destFilePath, outputData);
            return destFilePath;
        }

        private static byte[] WrapDatabaseData(DatabaseWrapContext wrapContext, byte[] rawData)
        {
            var encryptionFlag = (byte)(wrapContext.ShouldEncryptDatabase ? 1 : 0);
            var compressionFlag = (byte)(wrapContext.ShouldCompressDatabase ? 1 : 0);
            var cryptoProvider = wrapContext.CryptoProvider;
            var compressionProvider = wrapContext.CompressionProvider;

            using var writer = new BinaryWriter(new MemoryStream());
            writer.Write(encryptionFlag);

            if (wrapContext.ShouldEncryptDatabase)
            {
                var key = CreateDeterministicKey(rawData, cryptoProvider.EncryptionKeyLength);
                var output = wrapContext.ShouldCompressDatabase ? compressionProvider.Compress(rawData) : rawData;
                var cipherData = cryptoProvider.Encrypt(output, key);
                writer.Write(key);
                writer.Write(compressionFlag);
                writer.Write(cipherData);
            }
            else
            {
                var output = wrapContext.ShouldCompressDatabase ? compressionProvider.Compress(rawData) : rawData;
                writer.Write(compressionFlag);
                writer.Write(output);
            }

            return ((MemoryStream)writer.BaseStream).ToArray();
        }

        /// <summary>
        /// Replays the latest buffered progress report of the background job to
        /// <paramref name="onProgress"/> only when the overall percentage changes. It must be
        /// called from the polling loop inside the build coroutine, since the build steps are
        /// driven by manual MoveNext calls which do not expand nested iterators.
        /// </summary>
        /// <returns><c>true</c> if a progress report has been replayed; otherwise <c>false</c>.</returns>
        private static void ReportJobProgress<T>(BackgroundJob<T> job, Action<string, float> onProgress, ref int reportedPercent)
        {
            if (onProgress == null)
                return;

            job.GetProgress(out var message, out var value);
            var percent = (int)(value * 100f);
            if (percent == reportedPercent)
                return;

            reportedPercent = percent;
            onProgress(message, value);
        }

        /// <summary>
        /// The captured wrap context of the database files (encryption/compression flags and the
        /// provider instances). It is read from the settings on the main thread before the
        /// background generation threads start, so they never touch the ScriptableObject settings.
        /// </summary>
        private sealed class DatabaseWrapContext
        {
            internal readonly bool ShouldEncryptDatabase;

            internal readonly bool ShouldCompressDatabase;

            internal readonly IDatabaseCryptoProvider CryptoProvider;

            internal readonly IDatabaseCompressionProvider CompressionProvider;

            internal DatabaseWrapContext(bool shouldEncryptDatabase,
                bool shouldCompressDatabase,
                IDatabaseCryptoProvider cryptoProvider,
                IDatabaseCompressionProvider compressionProvider)
            {
                ShouldEncryptDatabase = shouldEncryptDatabase;
                ShouldCompressDatabase = shouldCompressDatabase;
                CryptoProvider = cryptoProvider;
                CompressionProvider = compressionProvider;
            }
        }

        /// <summary>
        /// Runs a work function on a background thread. The work function must not touch any Unity
        /// API; its progress reports are buffered by the job and replayed by the main thread
        /// polling coroutine, and its result and error are collected for the main thread.
        /// </summary>
        private sealed class BackgroundJob<T>
        {
            private readonly object lockObject = new();

            private string progressMessage = string.Empty;

            private float progressValue;

            private volatile bool completed;

            /// <summary>
            /// Gets the exception thrown by the work function, or <c>null</c> if it succeeded.
            /// </summary>
            internal Exception Error { get; private set; }

            /// <summary>Gets the result value of the work function.</summary>
            internal T Result { get; private set; }

            /// <summary>Gets a value indicating whether the work function has finished.</summary>
            internal bool IsCompleted => completed;

            private BackgroundJob()
            {
            }

            /// <summary>
            /// Starts the specified work function on a background thread. The work function
            /// receives a thread-safe progress reporting callback.
            /// </summary>
            internal static BackgroundJob<T> Start(Func<Action<string, float>, T> work)
            {
                var job = new BackgroundJob<T>();
                var report = new Action<string, float>(job.ReportProgress);
                Task.Run(() =>
                {
                    Exception error = null;
                    T result = default;
                    try
                    {
                        result = work(report);
                    }
                    catch (Exception e)
                    {
                        error = e;
                    }

                    job.Finish(result, error);
                });

                return job;
            }

            /// <summary>Reads the latest buffered progress report of the job.</summary>
            internal void GetProgress(out string message, out float value)
            {
                lock (lockObject)
                {
                    message = progressMessage;
                    value = progressValue;
                }
            }

            private void ReportProgress(string message, float value)
            {
                lock (lockObject)
                {
                    progressMessage = message;
                    progressValue = value;
                }
            }

            private void Finish(T result, Exception error)
            {
                Result = result;
                Error = error;
                completed = true;
            }
        }
    }
}