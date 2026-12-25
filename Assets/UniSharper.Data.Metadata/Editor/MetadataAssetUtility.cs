// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using ExcelDataReader;
using ReSharp.Data.IBoxDB;
using ReSharp.Extensions;
using ReSharp.Security.Cryptography;
using UniSharper;
using UniSharper.Data.Metadata;
using UniSharper.Data.Metadata.Providers;
using UnityEditor;

// ReSharper disable RedundantArgumentDefaultValue

namespace UniSharperEditor.Data.Metadata
{
    internal static class MetadataAssetUtility
    {
        /// <summary>
        /// The time slice in milliseconds of each frame when building metadata assets, so the
        /// editor window can repaint the progress display between slices. Larger slices reduce
        /// the editor loop overhead paid per yield; the window repaint itself does not depend
        /// on yielding since it is an asynchronous request.
        /// </summary>
        private const int FrameSliceMilliseconds = 150;

        /// <summary>
        /// The generation result of a single metadata entity script.
        /// </summary>
        private enum EntityScriptGenerationResult
        {
            /// <summary>
            /// The generated script content is the same as the existing script file.
            /// </summary>
            Unchanged,

            /// <summary>
            /// The script file has been written with the newly generated content.
            /// </summary>
            Generated,

            /// <summary>
            /// Failed to generate the script content or write the script file.
            /// </summary>
            Failed
        }

        private const string UnityPackageName = "io.github.idreamsofgame.unisharper.data.metadata";

        private const string DatabaseAssetFileExtension = FileExtensions.DatabaseFile + FileExtensions.UnityBinaryAssetFile;

        private const int IBoxDBHeaderCreatorCharCount = 128;

        private const int IBoxDBHeaderGuidCharCount = 36;

        private static readonly byte[] IBoxDBHeaderPrefix = Encoding.Unicode.GetBytes("<html><head><title>iBoxDB</title></head><body><!--");

        private static readonly MethodInfo EnsureTableMethod = Array.Find(typeof(IBoxDBAdapter).GetMethods(BindingFlags.Public | BindingFlags.Instance),
            method => method.Name == nameof(IBoxDBAdapter.EnsureTable)
                      && method.IsGenericMethodDefinition
                      && method.GetParameters().Length == 2
                      && method.GetParameters()[0].ParameterType == typeof(string)
                      && method.GetParameters()[1].ParameterType == typeof(string));

        private static readonly MethodInfo InsertMethod = Array.Find(typeof(IBoxDBAdapter).GetMethods(BindingFlags.Public | BindingFlags.Instance),
            method => method.Name == nameof(IBoxDBAdapter.Insert)
                      && method.IsGenericMethodDefinition
                      && method.GetParameters().Length == 2
                      && method.GetParameters()[0].ParameterType == typeof(string)
                      && method.GetParameters()[1].ParameterType.IsGenericParameter);

        // The compiled delegates are cached per entity type, so the per-row reflection
        // MethodInfo.Invoke calls and the argument array allocations are eliminated.
        private static readonly ConcurrentDictionary<Type, Func<IBoxDBAdapter, string, object, bool>> InsertDelegateCache = new();

        private static readonly ConcurrentDictionary<Type, Func<object>> EntityConstructorCache = new();

        private static readonly ConcurrentDictionary<(Type, string), Action<object, object>> PropertySetterCache = new();

        /// <summary>
        /// Gets a compiled delegate that inserts an entity of the specified type into the
        /// database adapter, cached per entity type.
        /// </summary>
        internal static Func<IBoxDBAdapter, string, object, bool> GetInsertDelegate(Type entityType)
        {
            return InsertDelegateCache.GetOrAdd(entityType,
                type =>
                {
                    var insertMethod = InsertMethod.MakeGenericMethod(type);
                    var adapterParameter = Expression.Parameter(typeof(IBoxDBAdapter), "adapter");
                    var tableNameParameter = Expression.Parameter(typeof(string), "tableName");
                    var dataParameter = Expression.Parameter(typeof(object), "data");
                    var call = Expression.Call(adapterParameter, insertMethod, tableNameParameter, Expression.Convert(dataParameter, type));
                    return Expression.Lambda<Func<IBoxDBAdapter, string, object, bool>>(call, adapterParameter, tableNameParameter, dataParameter).Compile();
                });
        }

        /// <summary>
        /// Gets a compiled delegate that creates an instance of the specified entity type,
        /// cached per entity type.
        /// </summary>
        internal static Func<object> GetEntityConstructor(Type entityType)
        {
            return EntityConstructorCache.GetOrAdd(entityType,
                type =>
                    Expression.Lambda<Func<object>>(Expression.Convert(Expression.New(type), typeof(object))).Compile());
        }

        /// <summary>
        /// Gets a compiled delegate that sets the specified property of an entity, cached per
        /// entity type and property name.
        /// </summary>
        internal static Action<object, object> GetPropertySetter(Type entityType, string propertyName)
        {
            return PropertySetterCache.GetOrAdd((entityType, propertyName),
                key =>
                {
                    var property = key.Item1.GetProperty(key.Item2, BindingFlags.Public | BindingFlags.Instance);
                    var targetParameter = Expression.Parameter(typeof(object), "target");
                    var valueParameter = Expression.Parameter(typeof(object), "value");
                    Debug.Assert(property != null, nameof(property) + " != null");
                    var call = Expression.Call(Expression.Convert(targetParameter, key.Item1), property.GetSetMethod(), Expression.Convert(valueParameter, property.PropertyType));
                    return Expression.Lambda<Action<object, object>>(call, targetParameter, valueParameter).Compile();
                });
        }

        private static string tempFolderPath;

        private static IDatabaseCryptoProvider databaseCryptoProvider;

        private static IDatabaseCompressionProvider databaseCompressionProvider;

        // The asset paths of the files written during building, they are imported together by one
        // AssetDatabase.Refresh when the build step finishes instead of importing one by one.
        private static readonly List<string> PendingAssetImportPaths = new();

        private static string TempFolderPath
        {
            get
            {
                if (string.IsNullOrEmpty(tempFolderPath))
                {
                    tempFolderPath = Path.Combine(Directory.GetCurrentDirectory(), "Temp", "UniSharper", "UniSharper.Data.Metadata", "Data");
                }

                if (!Directory.Exists(tempFolderPath))
                {
                    Directory.CreateDirectory(tempFolderPath);
                }

                return tempFolderPath;
            }
        }

        /// <summary>
        /// Creates metadata database files step by step, yielding the frame after each metadata
        /// entity so the editor window can repaint the progress display. The result is reported
        /// through <paramref name="onCompleted"/> when all steps are done.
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
            var groups = LoadExcelFileGroups(excelFilesFolderPath, onProgress);
            if (groups.Count == 0)
            {
                AssetDatabase.Refresh();
                onCompleted?.Invoke(true);
                yield break;
            }

            var result = false;
            var moduleBuilder = MetadataEntityTypeFactory.CreateModuleBuilder();
            foreach (var group in groups)
            {
                var info = $"Creating Database File for Entity {group.EntityName}...";
                var progress = (float)group.Index / groups.Count;
                onProgress?.Invoke(info, progress);

                var updateDatabaseFile = IsGroupDirty(group, addedExcelFiles, updatedExcelFiles, deletedExcelFiles);

                // Unchanged entities only need the structure rows (for the config record primary
                // key), so the full data parsing and the dynamic entity type creation are skipped.
                var options = settings.CreateExcelDataParseOptions();
                var rawInfoList = updateDatabaseFile
                    ? CreateMetadataEntityRawInfoList(options, group.StructureFileName, group.Tables)
                    : CreateMetadataEntityRawInfoList(options, group.StructureFileName, group.Tables[0]);
                Type entityType = null;
                List<MetadataEntity> entityDataList = null;
                if (updateDatabaseFile)
                {
                    entityType = MetadataEntityTypeFactory.CreateEntityType(moduleBuilder, group.EntityName, rawInfoList);
                    entityDataList = CreateEntityDataList(options, group.Tables, entityType, rawInfoList, group.StructureFileName);
                }

                var insertSteps = InsertEntityDataSteps(settings, dbFolderPath, group.EntityName, rawInfoList, entityDataList, group.Index, entityType, updateDatabaseFile, onProgress, groups.Count);
                while (insertSteps.MoveNext())
                    yield return null;

                result = true;

                // Yield the frame so the editor window can repaint the progress display.
                yield return null;
            }

            // Copy MetadataEntityDBConfig database file.
            if (result && (addedExcelFiles.Count > 0 || deletedExcelFiles.Count > 0))
            {
                CopyMetadataDatabaseFile(settings, dbFolderPath, MetadataEntityDBConfig.DatabaseLocalAddress);
            }

            // Import all the written asset files together at the end of the build.
            ImportPendingAssets();
            onCompleted?.Invoke(result);
        }

        /// <summary>
        /// Generates metadata entity scripts step by step, yielding the frame after each metadata
        /// entity so the editor window can repaint the progress display. The generation result is
        /// reported through <paramref name="onCompleted"/> when all steps are done.
        /// </summary>
        internal static IEnumerator GenerateMetadataEntityScripts(bool isCleanBuild, Action<string, float> onProgress, Action<MetadataEntityScriptsGenerationResult> onCompleted)
        {
            var settings = MetadataAssetSettings.Load(true);
            MetadataAssetSettings.CreateEntityScriptsStoreFolder(settings);

            var excelFilesFolderPath = MetadataAssetSettings.ExcelWorkbookFilesFolderPath;
            if (string.IsNullOrEmpty(excelFilesFolderPath) || !Directory.Exists(excelFilesFolderPath))
            {
                onCompleted?.Invoke(MetadataEntityScriptsGenerationResult.InvalidExcelWorkbookFilesFolderPath);
                yield break;
            }

            FindChangedExcelWorkbookFiles(settings, out var addedExcelFiles, out var updatedExcelFiles, out var deletedExcelFiles);

            // Try to delete redundant entity scripts and database files.
            var removedScripts = TryDeleteMetadataEntityScripts(settings);
            var removedDatabaseFiles = TryDeleteMetadataDatabaseFiles(settings);

            var result = removedScripts
                ? MetadataEntityScriptsGenerationResult.RedundantFilesRemoved
                : removedDatabaseFiles || deletedExcelFiles.Count > 0
                    ? MetadataEntityScriptsGenerationResult.Unchanged
                    : MetadataEntityScriptsGenerationResult.NothingChanged;
            var groups = LoadExcelFileGroups(excelFilesFolderPath, onProgress);
            foreach (var group in groups)
            {
                if (!isCleanBuild && !IsGroupDirty(group, addedExcelFiles, updatedExcelFiles, deletedExcelFiles))
                    continue;

                if (result == MetadataEntityScriptsGenerationResult.NothingChanged)
                    result = MetadataEntityScriptsGenerationResult.Unchanged;

                var info = $"Generating Metadata Entity Script: {group.EntityName}{FileExtensions.CSharpScriptFile}...";
                var progress = (float)(group.Index + 1) / groups.Count;
                onProgress?.Invoke(info, progress);

                var rawInfoList = CreateMetadataEntityRawInfoList(settings.CreateExcelDataParseOptions(), group.StructureFileName, group.Tables);
                var generationResult = GenerateMetadataEntityScript(settings, group.EntityName, rawInfoList);
                if (generationResult == EntityScriptGenerationResult.Generated)
                {
                    result = MetadataEntityScriptsGenerationResult.Generated;
                }
                else if (generationResult == EntityScriptGenerationResult.Failed)
                {
                    Debugger.LogError($"Generate metadata entity script failed: {group.EntityName}{FileExtensions.CSharpScriptFile}");
                    result = MetadataEntityScriptsGenerationResult.Failed;
                    break;
                }

                // Yield the frame so the editor window can repaint the progress display.
                yield return null;
            }

            // Import all the written entity scripts together at the end of the generation.
            ImportPendingAssets();
            onCompleted?.Invoke(result);
        }

        /// <summary>
        /// Imports all the pending asset files written during building by one
        /// <see cref="AssetDatabase.Refresh"/>, avoiding the per-file
        /// <see cref="AssetDatabase.ImportAsset"/> calls which slow down the build.
        /// </summary>
        internal static void ImportPendingAssets()
        {
            if (PendingAssetImportPaths.Count == 0)
                return;

            AssetDatabase.Refresh();
            PendingAssetImportPaths.Clear();
        }

        internal static void SaveExcelWorkbookFilesSnapshot()
        {
            var excelFilesFolderPath = MetadataAssetSettings.ExcelWorkbookFilesFolderPath;
            if (string.IsNullOrEmpty(excelFilesFolderPath) || !Directory.Exists(excelFilesFolderPath))
                return;

            var paths = FileUtility.GetExcelFilePathCollection(excelFilesFolderPath);
            var snapshot = new Dictionary<string, ExcelFileMetadata>();
            foreach (var path in paths)
            {
                var fileName = Path.GetFileName(path);
                var fileMetadata = ExcelFileMetadata.Create(path);
                snapshot.Add(fileName, fileMetadata);
            }

            ExcelFilesSnapshot.Save(snapshot);
        }

        internal static void ClearExcelWorkbookFilesSnapshot()
        {
            ExcelFilesSnapshot.Delete();
        }

        private static void FindChangedExcelWorkbookFiles(MetadataAssetSettings settings,
            out List<string> addedExcelFiles,
            out List<string> updatedExcelFiles,
            out List<string> deletedExcelFiles)
        {
            addedExcelFiles = new List<string>();
            updatedExcelFiles = new List<string>();
            deletedExcelFiles = new List<string>();

            var excelFilesFolderPath = MetadataAssetSettings.ExcelWorkbookFilesFolderPath;
            if (string.IsNullOrEmpty(excelFilesFolderPath) || !Directory.Exists(excelFilesFolderPath))
                return;

            var oldSnapshot = ExcelFilesSnapshot.Load();
            var paths = FileUtility.GetExcelFilePathCollection(excelFilesFolderPath);
            if (paths.Length == 0)
            {
                if (oldSnapshot.Count > 0)
                    deletedExcelFiles = oldSnapshot.Keys.ToList();
                return;
            }

            var newSnapshot = new Dictionary<string, ExcelFileMetadata>();
            foreach (var path in paths)
            {
                var fileName = Path.GetFileName(path);
                var currentExcelFileMetadata = ExcelFileMetadata.Create(path);
                newSnapshot.Add(fileName, currentExcelFileMetadata);

                var entityScriptName = GetEntityName(Path.GetFileNameWithoutExtension(path));
                var entityScriptFilePath = EditorPath.GetFullPath(settings.EntityScriptsStorePath, $"{entityScriptName}{FileExtensions.CSharpScriptFile}");
                if (!File.Exists(entityScriptFilePath))
                {
                    // New file.
                    addedExcelFiles.Add(fileName);
                    continue;
                }

                if (oldSnapshot.TryGetValue(fileName, out var oldExcelFileMetadata))
                {
                    // Updated file.
                    if (!oldExcelFileMetadata.Equals(currentExcelFileMetadata))
                        updatedExcelFiles.Add(fileName);
                }
                else
                {
                    // New file.
                    addedExcelFiles.Add(fileName);
                }
            }

            // Find deleted files.
            deletedExcelFiles.AddRange(oldSnapshot.Keys.Where(fileName => !newSnapshot.ContainsKey(fileName)));
        }

        private static void CopyMetadataDatabaseFile(MetadataAssetSettings settings,
            string dbFolderPath,
            long dbLocalAddress,
            string entityName = null)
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
            var outputData = WrapDatabaseData(settings, rawData);

            // Skip writing and importing when the generated content is identical to the existing file.
            if (File.Exists(destFilePath) && BytesEqual(File.ReadAllBytes(destFilePath), outputData))
                return;

            File.WriteAllBytes(destFilePath, outputData);
            PendingAssetImportPaths.Add(EditorPath.GetAssetPath(destFilePath));
        }

        internal static List<MetadataEntity> CreateEntityDataList(ExcelDataParseOptions options,
            DataTable table,
            Type entityClassType,
            List<EntityPropertyRawInfo> rawInfoList)
        {
            return CreateEntityDataList(options, new List<DataTable> { table }, entityClassType, rawInfoList);
        }

        internal static List<MetadataEntity> CreateEntityDataList(ExcelDataParseOptions options,
            List<DataTable> tables,
            Type entityClassType,
            List<EntityPropertyRawInfo> rawInfoList,
            string fileName = null)
        {
            var list = new List<MetadataEntity>();
            if (tables == null || tables.Count == 0)
                return list;

            var firstTable = tables[0];

            for (var tableIndex = 0; tableIndex < tables.Count; tableIndex++)
            {
                var table = tables[tableIndex];
                if (table == null || table.Rows.Count <= options.EntityDataStartingRowIndex)
                    continue;

                // The first worksheet defines the data structure, so for the other worksheets the
                // columns are matched by the property name definition row.
                Dictionary<int, int> columnMap = null;
                if (tableIndex > 0)
                {
                    var worksheetDisplayName = GetWorksheetDisplayName(table, tableIndex);
                    columnMap = CreateColumnMapByPropertyName(options, firstTable, table, rawInfoList, fileName, worksheetDisplayName);
                    if (columnMap.Count == 0)
                        continue;
                }

                for (var i = options.EntityDataStartingRowIndex; i < table.Rows.Count; ++i)
                {
                    var entityData = (MetadataEntity)GetEntityConstructor(entityClassType)();
                    foreach (var rowInfo in rawInfoList)
                    {
                        var column = rowInfo.Column;
                        if (columnMap != null && !columnMap.TryGetValue(rowInfo.Column, out column))
                            continue;

                        var cellValue = table.Rows[i][column].ToString();
                        var parser = PropertyTypeConverterFactory.GetParser(rowInfo.PropertyType);

                        if (parser != null)
                        {
                            var arrayElementSeparator = options.ArrayElementSeparator;
                            var value = parser(arrayElementSeparator, cellValue.Trim(), rowInfo);
                            GetPropertySetter(entityClassType, rowInfo.PropertyName)(entityData, value);
                        }
                        else
                        {
                            Debugger.LogWarning($"Type '{rowInfo.PropertyType}' is not supported!");
                        }
                    }

                    list.Add(entityData);
                }
            }

            return list;
        }

        private static Dictionary<int, int> CreateColumnMapByPropertyName(ExcelDataParseOptions options,
            DataTable firstTable,
            DataTable table,
            List<EntityPropertyRawInfo> rawInfoList,
            string fileName,
            string worksheetDisplayName)
        {
            var map = new Dictionary<int, int>();
            var nameRowIndex = options.EntityPropertyNameRowIndex;

            if (firstTable.Rows.Count <= nameRowIndex || table.Rows.Count <= nameRowIndex)
            {
                Debugger.LogWarning($"Worksheet '{worksheetDisplayName}' of Excel file '{fileName}' has no property name definition row, this worksheet will be ignored!");
                return map;
            }

            foreach (var rowInfo in rawInfoList)
            {
                var column = FindColumnByPropertyName(options, firstTable, table, rowInfo.Column);
                if (column >= 0)
                {
                    map.Add(rowInfo.Column, column);
                }
                else
                {
                    var propertyName = firstTable.Rows[nameRowIndex][rowInfo.Column].ToString().Trim();
                    Debugger.LogWarning($"Property '{propertyName}' not found in worksheet '{worksheetDisplayName}' of Excel file '{fileName}', its data will be ignored!");
                }
            }

            return map;
        }

        private static int FindColumnByPropertyName(ExcelDataParseOptions options,
            DataTable firstTable,
            DataTable table,
            int firstTableColumn)
        {
            var nameRowIndex = options.EntityPropertyNameRowIndex;
            if (firstTable.Rows.Count <= nameRowIndex || table.Rows.Count <= nameRowIndex)
                return -1;

            var propertyName = firstTable.Rows[nameRowIndex][firstTableColumn].ToString().Trim();
            if (string.IsNullOrEmpty(propertyName))
                return -1;

            for (var column = 0; column < table.Columns.Count; column++)
            {
                if (string.Equals(propertyName, table.Rows[nameRowIndex][column].ToString().Trim(), StringComparison.OrdinalIgnoreCase))
                    return column;
            }

            return -1;
        }

        private static string GetWorksheetDisplayName(DataTable table, int tableIndex) => string.IsNullOrEmpty(table.TableName) ? $"#{tableIndex + 1}" : table.TableName;

        internal static List<EntityPropertyRawInfo> CreateMetadataEntityRawInfoList(ExcelDataParseOptions options, string fileName, DataTable table)
        {
            var columns = table.Columns;
            var rows = table.Rows;
            var columnCount = columns.Count;
            var list = new List<EntityPropertyRawInfo>();

            for (var column = 0; column < columnCount; column++)
            {
                var propertyName = rows[options.EntityPropertyNameRowIndex][column].ToString();
                var propertyType = rows[options.EntityPropertyTypeRowIndex][column].ToString();
                var comment = rows[options.EntityPropertyCommentRowIndex][column].ToString();

                if (string.IsNullOrEmpty(propertyName))
                {
                    var worksheetDisplayName = GetWorksheetDisplayName(table, 0);
                    Debugger.LogWarning($"Invalid property name at column index {column}, column data will be ignored in worksheet '{worksheetDisplayName}' of Excel file '{fileName}'!");
                    continue;
                }

                if (string.IsNullOrEmpty(propertyType))
                {
                    var worksheetDisplayName = GetWorksheetDisplayName(table, 0);
                    Debugger.LogWarning($"Invalid property type with name '{propertyName}' at column index {column}, column data will be ignored in worksheet '{worksheetDisplayName}' of Excel file '{fileName}'!");
                    continue;
                }

                propertyName = propertyName.Trim().ToTitleCase();
                propertyType = propertyType.Trim();
                comment = FormatCommentString(comment.Trim());

                var rawInfo = PropertyRawInfoEditors.TryGetEditor(propertyType, out var edit)
                              ? edit(options, table, column, comment, propertyType, propertyName)
                              : new EntityPropertyRawInfo(column, comment, propertyType, propertyName);
                list.Add(rawInfo);
            }

            return list;
        }

        internal static List<EntityPropertyRawInfo> CreateMetadataEntityRawInfoList(ExcelDataParseOptions options, string fileName, List<DataTable> tables)
        {
            // The first worksheet defines the data structure (property comment, type, name and data
            // starting rows), the other worksheets only provide entity data rows.
            var rawInfoList = tables is { Count: > 0 } ? CreateMetadataEntityRawInfoList(options, fileName, tables[0]) : new List<EntityPropertyRawInfo>();
            if (rawInfoList.Count > 0)
                AppendEnumValuesFromOtherWorksheets(options, tables, rawInfoList);

            return rawInfoList;
        }

        private static void AppendEnumValuesFromOtherWorksheets(ExcelDataParseOptions options,
            List<DataTable> tables,
            List<EntityPropertyRawInfo> rawInfoList)
        {
            var firstTable = tables[0];

            foreach (var rawInfo in rawInfoList.Where(rowInfo => rowInfo.PropertyType.Equals(PropertyTypeNames.Enum)))
            {
                var enumValues = rawInfo.EnumValues;
                if (enumValues == null)
                    continue;

                var values = new List<string>(enumValues);
                var seenValues = new HashSet<string>(enumValues);

                for (var tableIndex = 1; tableIndex < tables.Count; tableIndex++)
                {
                    var table = tables[tableIndex];
                    if (table == null || table.Rows.Count <= options.EntityDataStartingRowIndex)
                        continue;

                    var column = FindColumnByPropertyName(options, firstTable, table, rawInfo.Column);
                    if (column < 0)
                        continue;

                    for (var row = options.EntityDataStartingRowIndex; row < table.Rows.Count; row++)
                    {
                        var enumValue = table.Rows[row][column].ToString().Trim();

                        if (!string.IsNullOrEmpty(enumValue) && seenValues.Add(enumValue))
                            values.Add(enumValue);
                    }
                }

                rawInfo.Parameters[2] = values.ToArray();
            }
        }

        private static void DeleteTempDbFiles()
        {
            FileUtil.DeleteFileOrDirectory(TempFolderPath);
        }

        private static byte[] WrapDatabaseData(MetadataAssetSettings settings, byte[] rawData)
        {
            var encryptionFlag = (byte)(settings.ShouldEncryptDatabase ? 1 : 0);
            var compressionFlag = (byte)(settings.ShouldCompressDatabase ? 1 : 0);
            var cryptoProvider = GetDatabaseCryptoProvider(settings);
            var compressionProvider = GetDatabaseCompressionProvider(settings);

            using var writer = new BinaryWriter(new MemoryStream());
            writer.Write(encryptionFlag);

            if (settings.ShouldEncryptDatabase)
            {
                var key = CreateDeterministicKey(rawData, cryptoProvider.EncryptionKeyLength);
                var output = settings.ShouldCompressDatabase ? compressionProvider.Compress(rawData) : rawData;
                var cipherData = cryptoProvider.Encrypt(output, key);
                writer.Write(key);
                writer.Write(compressionFlag);
                writer.Write(cipherData);
            }
            else
            {
                var output = settings.ShouldCompressDatabase ? compressionProvider.Compress(rawData) : rawData;
                writer.Write(compressionFlag);
                writer.Write(output);
            }

            return ((MemoryStream)writer.BaseStream).ToArray();
        }

        /// <summary>
        /// Creates a deterministic encryption key derived from the specified raw data, so that
        /// identical data is always encrypted with the same key.
        /// </summary>
        internal static byte[] CreateDeterministicKey(byte[] rawData, int keyLength)
        {
            var hash = ShaCryptoUtility.ComputeSha256Hash(rawData);
            if (keyLength == hash.Length)
                return hash;

            var key = new byte[keyLength];
            for (var i = 0; i < keyLength; i++)
                key[i] = hash[i % hash.Length];

            return key;
        }

        /// <summary>
        /// Replaces the random creator GUID in the iBoxDB file header with a deterministic GUID
        /// derived from the specified creator key, so that identical inputs generate identical
        /// database files.
        /// </summary>
        internal static void NormalizeDatabaseHeaderCreator(byte[] rawData, string creatorKey)
        {
            if (rawData == null || rawData.Length == 0 || string.IsNullOrEmpty(creatorKey))
                return;

            var prefixIndex = IndexOf(rawData, IBoxDBHeaderPrefix);
            if (prefixIndex < 0)
                return;

            var creatorIndex = prefixIndex + IBoxDBHeaderPrefix.Length;
            var creatorByteCount = IBoxDBHeaderCreatorCharCount * sizeof(char);
            if (creatorIndex + creatorByteCount > rawData.Length)
                return;

            var existingGuidText = Encoding.Unicode.GetString(rawData, creatorIndex, IBoxDBHeaderGuidCharCount * sizeof(char)).TrimEnd('\0');
            if (!Guid.TryParse(existingGuidText, out _))
                return;

            var deterministicGuidText = new Guid(Md5CryptoUtility.ComputeHash(Encoding.UTF8.GetBytes(creatorKey))).ToString("D");
            var guidBytes = Encoding.Unicode.GetBytes(deterministicGuidText);

            Array.Clear(rawData, creatorIndex, creatorByteCount);
            Array.Copy(guidBytes, 0, rawData, creatorIndex, Math.Min(guidBytes.Length, creatorByteCount));
        }

        private static int IndexOf(byte[] source, byte[] pattern)
        {
            if (source == null || pattern == null || pattern.Length == 0 || source.Length < pattern.Length)
                return -1;

            var maxIndex = source.Length - pattern.Length;
            for (var i = 0; i <= maxIndex; i++)
            {
                if (source[i] != pattern[0])
                    continue;

                var matched = true;
                for (var j = 1; j < pattern.Length; j++)
                {
                    if (source[i + j] != pattern[j])
                    {
                        matched = false;
                        break;
                    }
                }

                if (matched)
                    return i;
            }

            return -1;
        }

        internal static bool BytesEqual(byte[] source, byte[] target)
        {
            if (ReferenceEquals(source, target))
                return true;

            if (source == null || target == null || source.Length != target.Length)
                return false;

            for (var i = 0; i < source.Length; i++)
            {
                if (source[i] != target[i])
                    return false;
            }

            return true;
        }

        private static string GetEntityName(string fileNameWithoutExtension) => fileNameWithoutExtension.Split('-')[0].Trim().ToTitleCase();

        private static bool TryGetEntityNamesOfExcelFiles(out HashSet<string> entityNames)
        {
            entityNames = new HashSet<string>();
            var excelFilesFolderPath = MetadataAssetSettings.ExcelWorkbookFilesFolderPath;
            if (string.IsNullOrEmpty(excelFilesFolderPath) || !Directory.Exists(excelFilesFolderPath))
                return false;

            var paths = FileUtility.GetExcelFilePathCollection(excelFilesFolderPath);
            foreach (var path in paths)
            {
                entityNames.Add(GetEntityName(Path.GetFileNameWithoutExtension(path)));
            }

            return true;
        }

        private static bool IsGroupDirty(ExcelFileGroup group,
            List<string> addedExcelFiles,
            List<string> updatedExcelFiles,
            List<string> deletedExcelFiles)
        {
            if (group.FileNames.Any(fileName => addedExcelFiles.Contains(fileName) || updatedExcelFiles.Contains(fileName)))
                return true;

            return deletedExcelFiles.Any(fileName => GetEntityName(Path.GetFileNameWithoutExtension(fileName)) == group.EntityName);
        }

        internal static List<ExcelFileGroup> LoadExcelFileGroups(string excelFilesFolderPath, Action<string, float> onProgress = null)
        {
            var paths = FileUtility.GetExcelFilePathCollection(excelFilesFolderPath);
            if (paths.Length == 0)
            {
                Debugger.LogWarning("No excel files found!");
                return new List<ExcelFileGroup>();
            }

            return LoadExcelFileGroups(paths, onProgress);
        }

        internal static List<ExcelFileGroup> LoadExcelFileGroups(IList<string> excelFilePaths, Action<string, float> onProgress = null)
        {
            var groups = new List<ExcelFileGroup>();

            // Sort the file paths to keep the merging order and the structure source deterministic.
            var paths = new string[excelFilePaths.Count];
            excelFilePaths.CopyTo(paths, 0);
            Array.Sort(paths, StringComparer.Ordinal);

            for (var i = 0; i < paths.Length; i++)
            {
                var path = paths[i];
                var fileName = Path.GetFileName(path);
                onProgress?.Invoke($"Loading Excel Workbook File: {fileName}...", (float)(i + 1) / paths.Length);

                try
                {
                    var tables = ReadExcelFileDataTables(path);
                    if (tables is not { Count: > 0 })
                    {
                        Debugger.LogError($"Excel file '{fileName}' should have a table at least!");
                        continue;
                    }

                    // Excel files whose name contains a hyphen '-' are merged into one database named
                    // by the string before the first hyphen, e.g. 'AAMetadata-Module1' and
                    // 'AAMetadata-Module2' are merged into the database 'AAMetadata'.
                    var entityName = GetEntityName(Path.GetFileNameWithoutExtension(fileName));
                    var group = groups.Find(candidate => candidate.EntityName.Equals(entityName));
                    if (group == null)
                    {
                        group = new ExcelFileGroup { EntityName = entityName, StructureFileName = fileName, Index = groups.Count };
                        groups.Add(group);
                    }

                    group.FileNames.Add(fileName);
                    group.Tables.AddRange(tables);
                }
                catch (Exception e)
                {
                    Debugger.LogError($"fileName: {fileName}, error: {e}");
                    throw;
                }
            }

            return groups;
        }

        internal static DataTable ReadExcelFileDataTable(string filePath)
        {
            var tables = ReadExcelFileDataTables(filePath);
            return tables is { Count: > 0 } ? tables[0] : null;
        }

        internal static List<DataTable> ReadExcelFileDataTables(string filePath)
        {
            using var stream = File.OpenRead(filePath);
            using var reader = ExcelReaderFactory.CreateReader(stream);
            var result = reader.AsDataSet();
            if (result is not { Tables: { Count: > 0 } })
                return null;

            // Empty worksheets and worksheets whose name starts with "##" are ignored.
            var tables = new List<DataTable>(result.Tables.Count);
            tables.AddRange(result.Tables.Cast<DataTable>()
                .Where(table => table != null && !IsEmptyWorksheet(table) && !IsIgnoredWorksheetName(table.TableName)));

            return tables.Count > 0 ? tables : null;
        }

        private static bool IsEmptyWorksheet(DataTable table) => table.Columns.Count == 0 || table.Rows.Count == 0;

        private static bool IsIgnoredWorksheetName(string worksheetName) => !string.IsNullOrEmpty(worksheetName) && worksheetName.StartsWith("##", StringComparison.Ordinal);

        private static string FormatCommentString(string comment)
        {
            if (string.IsNullOrEmpty(comment))
                return comment;

            const string pattern = @"\r*\n";
            var regex = new Regex(pattern);
            return regex.Replace(comment, PlayerEnvironment.WindowsNewLine + "\t\t/// ");
        }

        private static string GenerateEntityScriptEnumString(List<EntityPropertyRawInfo> rawInfoList)
        {
            var stringBuilder = new StringBuilder();

            foreach (var rawInfo in rawInfoList.Where(rowInfo => rowInfo.PropertyType.Equals(PropertyTypeNames.Enum)))
            {
                var enumValuesString = new StringBuilder();
                var enumValueList = rawInfo.EnumValues;
                if (enumValueList == null)
                    continue;

                for (var j = 0; j < enumValueList.Length; j++)
                {
                    var enumValue = enumValueList[j];
                    enumValuesString.Append($"\t\t\t{enumValue}");

                    if (j >= enumValueList.Length - 1)
                        continue;

                    enumValuesString.Append(",").Append(PlayerEnvironment.WindowsNewLine);
                }

                if (stringBuilder.Length > 0)
                    stringBuilder.Append(PlayerEnvironment.WindowsNewLine)
                        .Append(PlayerEnvironment.WindowsNewLine);

                stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.EnumDefinition, rawInfo.Comment, rawInfo.EnumTypeName, enumValuesString);
            }

            if (stringBuilder.Length > 0)
                stringBuilder.Append(PlayerEnvironment.WindowsNewLine);

            return stringBuilder.ToString();
        }

        private static string GenerateEntityScriptFieldsString(List<EntityPropertyRawInfo> rawInfoList)
        {
            var stringBuilder = new StringBuilder();

            foreach (var rawInfo in rawInfoList.Where(rowInfo => PropertyTypeNames.IsUnityTypeArray(rowInfo.PropertyType)))
            {
                if (stringBuilder.Length > 0)
                    stringBuilder.Append(PlayerEnvironment.WindowsNewLine)
                        .Append(PlayerEnvironment.WindowsNewLine);

                var fieldType = rawInfo.PropertyType;
                var fieldName = rawInfo.UnityPropertyName.ToCamelCase();
                stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.PrivateField, fieldType, fieldName);
            }

            if (stringBuilder.Length > 0)
                stringBuilder.Append(PlayerEnvironment.WindowsNewLine);

            return stringBuilder.ToString();
        }

        private static string GenerateEntityScriptPropertiesString(List<EntityPropertyRawInfo> rawInfoList)
        {
            var stringBuilder = new StringBuilder();

            for (int i = 0, length = rawInfoList.Count; i < length; ++i)
            {
                var rawInfo = rawInfoList[i];
                var propertyType = rawInfo.PropertyType;
                if (PropertyStringEditors.TryGetEditor(propertyType, out var editor))
                {
                    editor(stringBuilder, rawInfo);
                }
                else
                {
                    stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.AutoImplementedProperty, rawInfo.Comment, propertyType, rawInfo.PropertyName);
                }

                if (i >= length - 1)
                    continue;

                stringBuilder.Append(PlayerEnvironment.WindowsNewLine)
                    .Append(PlayerEnvironment.WindowsNewLine);
            }

            return stringBuilder.ToString();
        }

        private static EntityScriptGenerationResult GenerateMetadataEntityScript(MetadataAssetSettings settings, string entityScriptName, List<EntityPropertyRawInfo> rawInfoList)
        {
            try
            {
                entityScriptName = entityScriptName.ToTitleCase();
                const string templateFileName = "NewMetadataEntityScriptTemplate.txt";
                var newLineStringLength = PlayerEnvironment.WindowsNewLine.Length;
                var scriptTextContent = ScriptTemplate.LoadScriptTemplateFile(templateFileName, UnityPackageName);
                scriptTextContent = scriptTextContent.Replace(ScriptTemplate.Placeholders.Namespace, settings.EntityScriptNamespace);
                scriptTextContent = scriptTextContent.Replace(ScriptTemplate.Placeholders.ScriptName, entityScriptName);

                // Enum string
                var enumString = GenerateEntityScriptEnumString(rawInfoList);
                var startIndex = scriptTextContent.IndexOf(ScriptTemplate.Placeholders.EnumInsideOfClass, StringComparison.Ordinal);
                if (string.IsNullOrEmpty(enumString))
                    scriptTextContent = scriptTextContent.Remove(startIndex - newLineStringLength, newLineStringLength);

                scriptTextContent = scriptTextContent.Replace(ScriptTemplate.Placeholders.EnumInsideOfClass, enumString);

                // Fields string
                var fieldsString = GenerateEntityScriptFieldsString(rawInfoList);
                startIndex = scriptTextContent.IndexOf(ScriptTemplate.Placeholders.Fields, StringComparison.Ordinal);
                if (string.IsNullOrEmpty(fieldsString))
                    scriptTextContent = scriptTextContent.Remove(startIndex - newLineStringLength, newLineStringLength);

                scriptTextContent = scriptTextContent.Replace(ScriptTemplate.Placeholders.Fields, fieldsString);

                scriptTextContent = scriptTextContent.Replace(ScriptTemplate.Placeholders.Properties, GenerateEntityScriptPropertiesString(rawInfoList));

                var scriptFilePath = EditorPath.GetFullPath(settings.EntityScriptsStorePath, $"{entityScriptName}{FileExtensions.CSharpScriptFile}");
                if (File.Exists(scriptFilePath) && string.Equals(File.ReadAllText(scriptFilePath), scriptTextContent, StringComparison.Ordinal))
                    return EntityScriptGenerationResult.Unchanged;

                var scriptAssetPath = EditorPath.GetAssetPath(scriptFilePath);
                File.WriteAllText(scriptFilePath, scriptTextContent, new UTF8Encoding(true));
                PendingAssetImportPaths.Add(scriptAssetPath);
                return EntityScriptGenerationResult.Generated;
            }
            catch (Exception exception)
            {
                Debugger.LogError(exception.ToString());
                return EntityScriptGenerationResult.Failed;
            }
        }

        private static IEnumerator InsertEntityDataSteps(MetadataAssetSettings settings,
            string dbFolderPath,
            string tableName,
            IList<EntityPropertyRawInfo> rowInfos,
            IList<MetadataEntity> entityDataList,
            int index,
            Type entityType,
            bool updateDatabaseFile = true,
            Action<string, float> onProgress = null,
            int groupCount = 1)
        {
            var tablePrimaryKey = rowInfos[0].PropertyName;
            var entityName = MetadataManager.GetRealTableName(tableName);
            var dbLocalAddress = index + 2L;
            const string dbName = nameof(MetadataEntityDBConfig);

            using var dbAdapter = new IBoxDBAdapter(TempFolderPath, MetadataEntityDBConfig.DatabaseLocalAddress);
            dbAdapter.EnsureTable<MetadataEntityDBConfig>(dbName, MetadataEntityDBConfig.TablePrimaryKey);
            dbAdapter.Open();
            var success = dbAdapter.Insert(new MetadataEntityDBConfig(entityName, tablePrimaryKey));
            if (!success)
                yield break;

            if (!updateDatabaseFile)
            {
                onProgress?.Invoke($"Creating Database File for Entity {tableName}...", (float)(index + 1) / groupCount);
                yield break;
            }

            using (var dataDBAdapter = new IBoxDBAdapter(TempFolderPath, dbLocalAddress))
            {
                EnsureTableMethod.MakeGenericMethod(entityType).Invoke(dataDBAdapter, new object[] { entityName, tablePrimaryKey });
                dataDBAdapter.Open();

                var insert = GetInsertDelegate(entityType);
                var reportedPercent = -1;
                var stopwatch = Stopwatch.StartNew();
                for (var i = 0; i < entityDataList.Count; i++)
                {
                    var data = entityDataList[i];
                    var result = insert(dataDBAdapter, entityName, data);

                    if (!result)
                        Debugger.LogWarning($"Can not write metadata ({data}) into database file: {tableName}!");

                    // Report progress only when the overall percentage changes to avoid
                    // repainting the window for every single row.
                    if (onProgress != null)
                    {
                        var overallProgress = (index + (i + 1) / (float)entityDataList.Count) / groupCount;
                        var percent = (int)(overallProgress * 100f);
                        if (percent != reportedPercent)
                        {
                            reportedPercent = percent;
                            onProgress($"Writing Data into Database for Entity {tableName}...", overallProgress);
                        }
                    }

                    // Yield the frame when the time slice runs out so the editor window
                    // can repaint the progress display.
                    if (stopwatch.ElapsedMilliseconds >= FrameSliceMilliseconds)
                    {
                        stopwatch.Reset();
                        yield return null;
                        stopwatch.Start();
                    }
                }
            }

            onProgress?.Invoke($"Creating Database File for Entity {tableName}...", (float)(index + 1) / groupCount);

            // Copy metadata entity database file.
            CopyMetadataDatabaseFile(settings, dbFolderPath, dbLocalAddress, tableName);
        }

        private static bool TryDeleteMetadataEntityScripts(MetadataAssetSettings settings)
        {
            if (!settings.ShouldRemoveRedundantFiles)
                return false;

            if (!TryGetEntityNamesOfExcelFiles(out var remainingEntityNames))
                return false;

            var scriptsFolderPath = EditorPath.GetFullPath(settings.EntityScriptsStorePath);
            if (string.IsNullOrEmpty(scriptsFolderPath) || !Directory.Exists(scriptsFolderPath))
                return false;

            var deleted = false;
            var scriptFilePaths = Directory.GetFiles(scriptsFolderPath, $"*{FileExtensions.CSharpScriptFile}", SearchOption.AllDirectories);
            foreach (var scriptFilePath in scriptFilePaths)
            {
                if (!IsRedundantEntityScript(settings, scriptFilePath, remainingEntityNames))
                    continue;

                if (DeleteAssetFile(scriptFilePath))
                    deleted = true;
            }

            if (deleted)
                AssetDatabase.Refresh();

            return deleted;
        }

        private static bool IsRedundantEntityScript(MetadataAssetSettings settings, string scriptFilePath, HashSet<string> remainingEntityNames)
        {
            try
            {
                var scriptContent = File.ReadAllText(scriptFilePath);
                var partialClassNames = GetPartialClassNamesInNamespace(scriptContent, settings.EntityScriptNamespace);
                return partialClassNames.Count > 0 && partialClassNames.All(className => !remainingEntityNames.Contains(className));
            }
            catch (Exception e)
            {
                Debugger.LogError(e.ToString());
                return false;
            }
        }

        private static List<string> GetPartialClassNamesInNamespace(string scriptContent, string namespaceName)
        {
            var classNames = new List<string>();
            if (string.IsNullOrEmpty(scriptContent))
                return classNames;

            if (!string.IsNullOrEmpty(namespaceName))
            {
                var namespacePattern = $@"\bnamespace\s+{Regex.Escape(namespaceName)}\b";
                if (!Regex.IsMatch(scriptContent, namespacePattern))
                    return classNames;
            }

            var matches = Regex.Matches(scriptContent, @"\bpartial\s+class\s+([A-Za-z_][A-Za-z0-9_]*)");
            foreach (Match match in matches)
            {
                if (match.Groups.Count > 1)
                    classNames.Add(match.Groups[1].Value);
            }

            return classNames;
        }

        private static bool TryDeleteMetadataDatabaseFiles(MetadataAssetSettings settings)
        {
            if (!settings.ShouldRemoveRedundantFiles)
                return false;

            if (!TryGetEntityNamesOfExcelFiles(out var remainingEntityNames))
                return false;

            var databaseFolderPath = EditorPath.GetFullPath(settings.MetadataPersistentStorePath);
            if (string.IsNullOrEmpty(databaseFolderPath) || !Directory.Exists(databaseFolderPath))
                return false;

            var deleted = false;
            var configFileName = $"{nameof(MetadataEntityDBConfig)}{DatabaseAssetFileExtension}";
            var filePaths = Directory.GetFiles(databaseFolderPath);
            foreach (var filePath in filePaths)
            {
                var fileName = Path.GetFileName(filePath);
                if (fileName.Equals(configFileName, StringComparison.OrdinalIgnoreCase))
                {
                    if (remainingEntityNames.Count == 0 && DeleteAssetFile(filePath))
                        deleted = true;
                    continue;
                }

                if (!fileName.EndsWith(DatabaseAssetFileExtension, StringComparison.OrdinalIgnoreCase))
                    continue;

                var entityName = fileName.Substring(0, fileName.Length - DatabaseAssetFileExtension.Length);
                if (remainingEntityNames.Contains(entityName))
                    continue;

                if (DeleteAssetFile(filePath))
                    deleted = true;
            }

            if (deleted)
                AssetDatabase.Refresh();

            return deleted;
        }

        private static bool DeleteAssetFile(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                    return false;

                var assetPath = EditorPath.GetAssetPath(filePath);
                if (!string.IsNullOrEmpty(assetPath) && AssetDatabase.DeleteAsset(assetPath))
                    return true;

                // Plan B: Try to delete file by using class FileUtil.
                var metaFilePath = $"{filePath}{FileExtensions.UnityMetaFile}";
                FileUtil.DeleteFileOrDirectory(filePath);
                FileUtil.DeleteFileOrDirectory(metaFilePath);
                if (!File.Exists(filePath) && !File.Exists(metaFilePath))
                    return true;

                Debugger.LogError($"Failed to delete redundant file: {filePath}");
                return false;
            }
            catch (Exception e)
            {
                Debugger.LogError(e.ToString());
                return false;
            }
        }

        private static IDatabaseCryptoProvider GetDatabaseCryptoProvider(MetadataAssetSettings settings)
        {
            if (databaseCryptoProvider != null)
                return databaseCryptoProvider;

            var type = Type.GetType(settings.DatabaseCryptoProvider);
            if (type == null)
                return null;

            databaseCryptoProvider = Activator.CreateInstance(type) as IDatabaseCryptoProvider;
            return databaseCryptoProvider;
        }

        private static IDatabaseCompressionProvider GetDatabaseCompressionProvider(MetadataAssetSettings settings)
        {
            if (databaseCompressionProvider != null)
                return databaseCompressionProvider;

            var type = Type.GetType(settings.DatabaseCompressionProvider);
            if (type == null)
                return null;

            databaseCompressionProvider = Activator.CreateInstance(type) as IDatabaseCompressionProvider;
            return databaseCompressionProvider;
        }
    }
}