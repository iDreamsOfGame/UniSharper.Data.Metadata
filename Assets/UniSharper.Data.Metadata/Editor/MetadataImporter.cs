// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System;
using System.Globalization;
using System.IO;
using UniSharperEditor.Extensions;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.Compilation;
using UnityEngine;

namespace UniSharperEditor.Data.Metadata
{
    internal class MetadataImporter
    {
        private sealed class PendingBuildState
        {
            internal string Token { get; set; }

            internal DateTime TimestampUtc { get; set; }

            internal bool ScriptsChanged { get; set; }
        }

        private static class PendingBuild
        {
            private const char FieldSeparator = '|';

            private const int FieldCount = 3;

            private const int TokenFieldIndex = 0;

            private const int TimestampFieldIndex = 1;

            private const int ScriptsChangedFieldIndex = 2;

            private const string ScriptsChangedTrue = "1";

            private const string ScriptsChangedFalse = "0";

            private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

            private static readonly string PrefKey = $"{typeof(MetadataImporter).FullName}.pendingBuild";

            internal static void Begin(bool scriptsChanged)
            {
                // A second build request may observe the already written scripts as unchanged while the
                // current AppDomain is still stale, so never downgrade a pending build that needs a reload.
                if (TryLoad(out var pendingBuild) && pendingBuild.ScriptsChanged)
                    scriptsChanged = true;

                var value = $"{Guid.NewGuid():N}{FieldSeparator}{DateTime.UtcNow.Ticks}{FieldSeparator}{(scriptsChanged ? ScriptsChangedTrue : ScriptsChangedFalse)}";
                EditorPrefsUtility.SetString(PrefKey, value);
            }

            internal static bool TryLoad(out PendingBuildState pendingBuild)
            {
                pendingBuild = null;
                var value = EditorPrefsUtility.GetString(PrefKey, string.Empty);
                if (string.IsNullOrEmpty(value))
                    return false;

                var fields = value.Split(FieldSeparator);
                if (fields.Length != FieldCount ||
                    !long.TryParse(fields[TimestampFieldIndex], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks) ||
                    ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
                {
                    Clear();
                    return false;
                }

                var timestamp = new DateTime(ticks, DateTimeKind.Utc);
                if (DateTime.UtcNow - timestamp > MaxAge)
                {
                    Clear();
                    return false;
                }

                pendingBuild = new PendingBuildState
                {
                    Token = fields[TokenFieldIndex],
                    TimestampUtc = timestamp,
                    ScriptsChanged = fields[ScriptsChangedFieldIndex] == ScriptsChangedTrue
                };
                return true;
            }

            internal static void Clear()
            {
                EditorPrefsUtility.DeletePreference(PrefKey);
            }
        }
        
        private const float LabelWidth = 275f;

        private const float Padding = 10;

        private const int MaxIntValue = 5;

        private readonly MetadataAssetSettings settings;

        private static bool isPendingDatabaseBuildRunning;

        private static GUIStyle titleBoxGUIStyle;

        private static GUIStyle BoxGUIStyle
        {
            get
            {
                if (titleBoxGUIStyle == null)
                {
                    titleBoxGUIStyle = new GUIStyle(EditorStyles.helpBox)
                    {
                        alignment = TextAnchor.MiddleLeft,
                        margin = new RectOffset { top = 8, bottom = 8 },
                        padding = new RectOffset { left = 10, right = 10 },
                        font = EditorStyles.label.font,
                        fontSize = 14,
                        richText = true
                    };

                    var textColor = GUI.skin.button.normal.textColor;
                    titleBoxGUIStyle.normal.textColor = textColor;
                    titleBoxGUIStyle.hover.textColor = textColor;
                    titleBoxGUIStyle.focused.textColor = textColor;
                    titleBoxGUIStyle.active.textColor = textColor;
                }

                return titleBoxGUIStyle;
            }
        }

        private static readonly GUILayoutOption TitleBoxHeight = GUILayout.Height(30);

        internal MetadataImporter(MetadataAssetSettings settings)
        {
            this.settings = settings;
        }
        
        internal static void OnEntityScriptsCompilationFinished(object context)
        {
            CompilationPipeline.compilationFinished -= OnEntityScriptsCompilationFinished;

            if (!PendingBuild.TryLoad(out var pendingBuild))
                return;

            // When entity scripts have changed, compilationFinished fires in the old AppDomain before
            // the domain reload, so the database files must be created after [DidReloadScripts].
            if (pendingBuild.ScriptsChanged && !EditorUtility.scriptCompilationFailed)
                return;

            RunPendingDatabaseBuild();
        }

        [DidReloadScripts]
        private static void OnScriptsReloaded()
        {
            RunPendingDatabaseBuild();
        }

        private static void RunPendingDatabaseBuild()
        {
            if (isPendingDatabaseBuildRunning || !PendingBuild.TryLoad(out _))
                return;

            isPendingDatabaseBuildRunning = true;
            try
            {
                PendingBuild.Clear();

                if (EditorUtility.scriptCompilationFailed)
                {
                    if (EditorUtility.DisplayDialog("Error", "Failed to compile metadata entity scripts!", "OK"))
                        InternalEditorUtility.ClearProgressBar();
                    return;
                }

                try
                {
                    var result = MetadataAssetUtility.CreateMetadataDatabaseFiles();

                    if (result)
                    {
                        MetadataAssetUtility.SaveExcelWorkbookFilesSnapshot();
                        EditorUtility.DisplayDialog("Success", "Build success!", "OK");
                    }
                    else
                    {
                        EditorUtility.DisplayDialog("Error", "Failed to create metadata database files!", "OK");
                    }
                }
                catch (Exception e)
                {
                    Debugger.LogException(e);
                }
                finally
                {
                    InternalEditorUtility.ClearProgressBar();
                }
            }
            finally
            {
                isPendingDatabaseBuildRunning = false;
            }
        }

        private static void DrawTitleLabel(string text)
        {
            GUILayout.Box(text, BoxGUIStyle, TitleBoxHeight);
        }

        private static void BuildAssets(bool isCleanBuild = true)
        {
            if (EditorUtility.scriptCompilationFailed)
                return;

            UniEditorUtility.ClearConsole();

            try
            {
                var result = MetadataAssetUtility.GenerateMetadataEntityScripts(isCleanBuild);
                switch (result)
                {
                    case MetadataEntityScriptsGenerationResult.NothingChanged:
                        if (EditorUtility.DisplayDialog("Failed", "Nothing changed in Excel workbook files.", "OK"))
                            InternalEditorUtility.ClearProgressBar();
                        break;

                    case MetadataEntityScriptsGenerationResult.Failed:
                        if (EditorUtility.DisplayDialog("Failed", "Failed to generate metadata entity scripts!", "OK"))
                            InternalEditorUtility.ClearProgressBar();
                        break;

                    default:
                        PendingBuild.Begin(result == MetadataEntityScriptsGenerationResult.Generated);
                        CompilationPipeline.compilationFinished -= OnEntityScriptsCompilationFinished;
                        CompilationPipeline.compilationFinished += OnEntityScriptsCompilationFinished;

                        if (isCleanBuild)
                            CompilationPipeline.RequestScriptCompilation(RequestScriptCompilationOptions.CleanBuildCache);
                        else
                            CompilationPipeline.RequestScriptCompilation();

                        EditorUtility.DisplayProgressBar("Hold on...", "Compiling metadata entity scripts...", 0f);
                        break;
                }
            }
            catch (Exception e)
            {
                PendingBuild.Clear();
                Debugger.LogException(e);
            }
        }

        private static void RebuildAssets()
        {
            // Clear cache.
            MetadataAssetUtility.ClearExcelWorkbookFilesSnapshot();

            // Then build assets.
            BuildAssets();
        }

        internal void DrawEditorGUI()
        {
            if (!settings)
                return;

            EditorGUILayout.BeginHorizontal();
            {
                EditorGUILayout.Space(Padding);

                EditorGUILayout.BeginVertical();
                {
                    var settingsSerializedObject = new SerializedObject(settings);
                    
                    // Import Settings
                    DrawImportSettingsFields();

                    EditorGUILayout.Space(5);

                    // Other Settings
                    DrawOtherSettingsFields(settingsSerializedObject);
                    
                    var isDirty = settingsSerializedObject.ApplyModifiedProperties();
                    if (isDirty)
                        settings.Save();

                    EditorGUILayout.Space(10);

                    // Build Assets Button
                    DrawBuildButtons();
                }
                EditorGUILayout.EndVertical();

                EditorGUILayout.Space(Padding);
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawImportSettingsFields()
        {
            const string title = "Import Settings";
            DrawTitleLabel(title);

            // Excel Sheets Folder Path
            if (!string.IsNullOrEmpty(MetadataAssetSettings.ExcelWorkbookFilesFolderPath) && !Directory.Exists(MetadataAssetSettings.ExcelWorkbookFilesFolderPath))
                MetadataAssetSettings.ExcelWorkbookFilesFolderPath = string.Empty;

            MetadataAssetSettings.ExcelWorkbookFilesFolderPath = UniEditorGUILayout.FolderField(new GUIContent("Excel Workbook Files Folder Path",
                    "The folder path where to locate excel workbook files."),
                MetadataAssetSettings.ExcelWorkbookFilesFolderPath,
                "Excel Workbook Files Folder Path",
                string.Empty,
                string.Empty,
                LabelWidth);

            // Metadata Persistent Store Path
            var metadataPersistentStoreAbsolutePath = UniEditorGUILayout.FolderField(new GUIContent("Metadata Persistent Store Path",
                    "The folder path where to store metadata."),
                settings.MetadataPersistentStorePath,
                "Metadata Persistent Store Path",
                settings.MetadataPersistentStorePath,
                string.Empty,
                LabelWidth);

            if (EditorPath.TryGetAssetPath(metadataPersistentStoreAbsolutePath, out var metadataPersistentStoreAssetPath))
            {
                settings.MetadataPersistentStorePath = metadataPersistentStoreAssetPath;
            }
            else
            {
                Debugger.LogError("The 'Metadata Persistent Store Path' you choose is invalid path, please select the folder in the project!");
            }

            // Metadata Entity Scripts Store Path
            var entityScriptsStoreAbsolutePath = UniEditorGUILayout.FolderField(new GUIContent("Entity Scripts Store Path",
                    "The folder path where to store metadata entity scripts."),
                settings.EntityScriptsStorePath,
                "Entity Scripts Store Path",
                settings.EntityScriptsStorePath,
                string.Empty,
                LabelWidth);

            if (EditorPath.TryGetAssetPath(entityScriptsStoreAbsolutePath, out var entityScriptsStoreAssetPath))
            {
                settings.EntityScriptsStorePath = entityScriptsStoreAssetPath;
            }
            else
            {
                Debugger.LogError("The 'Entity Scripts Store Path' you choose is invalid path, please select the folder in the project!");
            }

            // Metadata Entity Namespace
            using (new UniEditorGUILayout.FieldScope(LabelWidth))
            {
                settings.EntityScriptNamespace = EditorGUILayout.TextField(new GUIContent("Entity Script Namespace",
                        "The namespace of entity script."),
                    settings.EntityScriptNamespace);
            }

            // Metadata Entity Property Comment Row Index
            using (new UniEditorGUILayout.FieldScope(LabelWidth))
            {
                settings.EntityPropertyCommentRowIndex = EditorGUILayout.IntSlider(new GUIContent("Entity Property Comment Definition Row Index",
                        "The row index of entity property comment definition."),
                    settings.EntityPropertyCommentRowIndex,
                    0,
                    MaxIntValue);
            }

            // Metadata Entity Property Type Row Index
            using (new UniEditorGUILayout.FieldScope(LabelWidth))
            {
                settings.EntityPropertyTypeRowIndex = EditorGUILayout.IntSlider(new GUIContent("Entity Property Type Definition Row Index",
                        "The row index of entity property type definition."),
                    settings.EntityPropertyTypeRowIndex,
                    0,
                    MaxIntValue);
            }

            // Metadata Entity Property Name Row Index
            using (new UniEditorGUILayout.FieldScope(LabelWidth))
            {
                settings.EntityPropertyNameRowIndex = EditorGUILayout.IntSlider(new GUIContent("Entity Property Name Definition Row Index",
                        "The row index of entity property name definition."),
                    settings.EntityPropertyNameRowIndex,
                    0,
                    MaxIntValue);
            }

            // Metadata Entity Property Value Starting Row Index
            using (new UniEditorGUILayout.FieldScope(LabelWidth))
            {
                settings.EntityDataStartingRowIndex = EditorGUILayout.IntSlider(new GUIContent("Entity Data Starting Row Index",
                        "The row index and after will be entity data definitions."),
                    settings.EntityDataStartingRowIndex,
                    0,
                    MaxIntValue);
            }
        }

        private void DrawOtherSettingsFields(SerializedObject settingsSerializedObject)
        {
            const string title = "Other Settings";
            DrawTitleLabel(title);

            // Array element separator
            using (new UniEditorGUILayout.FieldScope(LabelWidth))
            {
                var arrayElementSeparatorString = settings.ArrayElementSeparator.ToString();
                arrayElementSeparatorString = EditorGUILayout.TextField(new GUIContent("Array Element Separator",
                        "A character that delimits the substrings in cell to generate array elements."),
                    arrayElementSeparatorString);

                if (!string.IsNullOrEmpty(arrayElementSeparatorString) && arrayElementSeparatorString.Length > 0)
                    settings.ArrayElementSeparator = arrayElementSeparatorString[0];
            }

            // Encrypt database or not.
            var label = new GUIContent("Encrypt Database", "Encrypt Database or not.");
            settings.ShouldEncryptDatabase = EditorGUILayout.BeginToggleGroup(label, settings.ShouldEncryptDatabase);
            {
                using (new UniEditorGUILayout.FieldScope(LabelWidth))
                {
                    var serializedProperty = settingsSerializedObject.FindProperty("databaseCryptoProvider");
                    EditorGUILayout.PropertyField(serializedProperty, new GUIContent("Database Crypto Provider"));
                }
            }
            EditorGUILayout.EndToggleGroup();
            
            // Compress database or not.
            label = new GUIContent("Compress Database", "Compress Database or not.");
            settings.ShouldCompressDatabase = EditorGUILayout.BeginToggleGroup(label, settings.ShouldCompressDatabase);
            {
                using (new UniEditorGUILayout.FieldScope(LabelWidth))
                {
                    var serializedProperty = settingsSerializedObject.FindProperty("databaseCompressionProvider");
                    EditorGUILayout.PropertyField(serializedProperty, new GUIContent("Database Compression Provider"));
                }
            }
            EditorGUILayout.EndToggleGroup();

            // Remove redundant files or not.
            using (new UniEditorGUILayout.FieldScope(LabelWidth))
            {
                settings.ShouldRemoveRedundantFiles = EditorGUILayout.Toggle(new GUIContent("Remove Redundant Files",
                        "Remove redundant database files and entity scripts or not."),
                    settings.ShouldRemoveRedundantFiles);
            }
        }

        private static void DrawBuildButtons()
        {
            EditorGUILayout.BeginHorizontal();
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Build Metadata Assets", GUILayout.Width(LabelWidth), GUILayout.Height(25)))
                    BuildAssets(false);

                GUILayout.Space(10);

                if (GUILayout.Button("Rebuild Metadata Assets", GUILayout.Width(LabelWidth), GUILayout.Height(25)))
                    RebuildAssets();
                GUILayout.FlexibleSpace();
            }
            EditorGUILayout.EndHorizontal();
        }
    }
}