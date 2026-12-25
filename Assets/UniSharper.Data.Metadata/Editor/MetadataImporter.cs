// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System;
using System.Collections;
using System.IO;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace UniSharperEditor.Data.Metadata
{
    internal class MetadataImporter
    {
        private const float LabelWidth = 275f;

        private const float Padding = 10;

        private const int MaxIntValue = 5;

        private const float StatusAreaMinHeight = 96f;

        private readonly MetadataAssetSettings settings;

        private readonly EditorWindow window;

        private bool isBuilding;

        private DateTime buildStartTime;

        private IEnumerator buildSteps;

        private string statusMessage;

        private MessageType statusMessageType;

        private string progressMessage;

        private float progressValue;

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

        private static GUIStyle statusTitleStyle;

        private static GUIStyle StatusTitleStyle
        {
            get
            {
                statusTitleStyle ??= new GUIStyle(EditorStyles.label)
                {
                    alignment = TextAnchor.MiddleLeft,
                    margin = new RectOffset(0, 0, 0, 4),
                    font = EditorStyles.label.font,
                    fontSize = 14,
                    richText = true,
                    normal =
                    {
                        textColor = BoxGUIStyle.normal.textColor
                    }
                };

                return statusTitleStyle;
            }
        }

        private static GUIStyle statusAreaStyle;

        private static GUIStyle StatusAreaStyle
        {
            get
            {
                statusAreaStyle ??= new GUIStyle(EditorStyles.helpBox)
                {
                    padding = new RectOffset(14, 14, 12, 12)
                };

                return statusAreaStyle;
            }
        }

        private static readonly GUILayoutOption TitleBoxHeight = GUILayout.Height(30);

        private static Color StatusAreaBorderColor => new(35f / 255f, 35f / 255f, 35f / 255f, 1f);

        internal MetadataImporter(MetadataAssetSettings settings, EditorWindow window)
        {
            this.settings = settings;
            this.window = window;
        }

        private static void DrawTitleLabel(string text)
        {
            GUILayout.Box(text, BoxGUIStyle, TitleBoxHeight);
        }

        private void BuildAssets(bool isCleanBuild = true)
        {
            if (isBuilding)
                return;

            buildStartTime = DateTime.Now;

            if (EditorUtility.scriptCompilationFailed)
            {
                SetStatus("Script compilation failed, please fix the compilation errors first.", MessageType.Error);
                return;
            }

            UniEditorUtility.ClearConsole();
            BeginBuild("Preparing to build metadata assets...");
            buildSteps = BuildSteps(isCleanBuild);
            EditorApplication.update += ExecuteBuildStep;
        }

        private IEnumerator BuildSteps(bool isCleanBuild)
        {
            MetadataEntityScriptsGenerationResult scriptsResult = default;
            var scriptSteps = MetadataAssetUtility.GenerateMetadataEntityScripts(isCleanBuild, ReportProgress, result => scriptsResult = result);
            while (scriptSteps.MoveNext())
                yield return null;

            switch (scriptsResult)
            {
                case MetadataEntityScriptsGenerationResult.NothingChanged:
                    SetStatus("Nothing changed in Excel workbook files.", MessageType.Warning);
                    yield break;

                case MetadataEntityScriptsGenerationResult.InvalidExcelWorkbookFilesFolderPath:
                    SetStatus("'Excel Workbook Files Folder Path' is not valid path!", MessageType.Error);
                    yield break;

                case MetadataEntityScriptsGenerationResult.Failed:
                    SetStatus("Failed to generate metadata entity scripts!", MessageType.Error);
                    yield break;
            }

            // Database files are generated from dynamically created entity types, so they do not
            // need to wait for the generated entity scripts to be compiled.
            var databaseSucceeded = false;
            var databaseSteps = MetadataAssetUtility.CreateMetadataDatabaseFiles(ReportProgress, result => databaseSucceeded = result);
            while (databaseSteps.MoveNext())
                yield return null;

            if (!databaseSucceeded)
            {
                SetStatus("Failed to create metadata database files!", MessageType.Error);
                yield break;
            }

            MetadataAssetUtility.SaveExcelWorkbookFilesSnapshot();
            SetStatus($"Build success! (Elapsed time: {FormatElapsedTime(DateTime.Now - buildStartTime)})", MessageType.Info);

            if (scriptsResult is MetadataEntityScriptsGenerationResult.Generated or MetadataEntityScriptsGenerationResult.RedundantFilesRemoved)
            {
                if (isCleanBuild)
                {
                    CompilationPipeline.RequestScriptCompilation(RequestScriptCompilationOptions.CleanBuildCache);
                }
                else
                {
                    CompilationPipeline.RequestScriptCompilation();
                }
            }
        }

        private void ExecuteBuildStep()
        {
            try
            {
                if (buildSteps == null || !buildSteps.MoveNext())
                    FinishBuild();
            }
            catch (Exception e)
            {
                Debugger.LogException(e);
                SetStatus($"Failed to build metadata assets: {e.Message}", MessageType.Error);
                FinishBuild();
            }
        }

        private void FinishBuild()
        {
            buildSteps = null;
            EditorApplication.update -= ExecuteBuildStep;
            EndBuild();
        }

        private void RebuildAssets()
        {
            // Clear cache.
            MetadataAssetUtility.ClearExcelWorkbookFilesSnapshot();

            // Then build assets.
            BuildAssets();
        }

        private void BeginBuild(string message)
        {
            isBuilding = true;
            statusMessage = string.Empty;
            progressMessage = message;
            progressValue = 0f;
            RepaintWindow();
        }

        private void EndBuild()
        {
            isBuilding = false;
            progressMessage = string.Empty;
            progressValue = 0f;
            RepaintWindow();
        }

        private void ReportProgress(string message, float progress)
        {
            progressMessage = message;

            // Empty messages mean no specific status yet ("Processing..." is displayed);
            // keep the progress bar at its current value instead of jumping.
            if (!string.IsNullOrEmpty(message))
                progressValue = Mathf.Clamp01(progress);

            RepaintWindow();
        }

        private void SetStatus(string message, MessageType messageType)
        {
            statusMessage = message;
            statusMessageType = messageType;
            RepaintWindow();
        }

        private static string FormatElapsedTime(TimeSpan elapsed)
        {
            if (elapsed.TotalHours >= 1d)
                return $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m {elapsed.Seconds}s";

            if (elapsed.TotalMinutes >= 1d)
                return $"{elapsed.Minutes}m {elapsed.Seconds}s";

            return elapsed.TotalSeconds < 1d ? $"{elapsed.Milliseconds}ms" : $"{elapsed.Seconds}s";
        }

        private void RepaintWindow()
        {
            if (window)
                window.Repaint();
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

                    EditorGUILayout.Space(10);

                    // Operation status and progress
                    DrawOperationStatus();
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

        private void DrawBuildButtons()
        {
            using (new EditorGUI.DisabledScope(isBuilding))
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

        private void DrawOperationStatus()
        {
            EditorGUILayout.BeginVertical(StatusAreaStyle, GUILayout.MinHeight(StatusAreaMinHeight));
            {
                EditorGUILayout.LabelField("Operation Status", StatusTitleStyle);

                EditorGUILayout.Space(2);

                if (isBuilding)
                {
                    var message = string.IsNullOrEmpty(progressMessage) ? "Processing..." : progressMessage;
                    EditorGUILayout.Space(6);
                    EditorGUILayout.LabelField(message, EditorStyles.wordWrappedLabel);
                    var progressRect = GUILayoutUtility.GetRect(18f, 18f, GUILayout.ExpandWidth(true));
                    EditorGUI.ProgressBar(progressRect, progressValue, $"{Mathf.RoundToInt(progressValue * 100f)}%");
                }
                else if (!string.IsNullOrEmpty(statusMessage))
                {
                    var statusContent = new GUIContent(statusMessage, GetStatusIcon(statusMessageType));
                    EditorGUILayout.Space(6);
                    EditorGUILayout.LabelField(statusContent, EditorStyles.wordWrappedLabel);
                }
                else
                {
                    var guiContent = new GUIContent("Ready.", GetStatusIcon(MessageType.Info));
                    EditorGUILayout.Space(6);
                    EditorGUILayout.LabelField(guiContent, EditorStyles.wordWrappedLabel);
                }
            }
            EditorGUILayout.EndVertical();

            DrawStatusAreaBorder(GUILayoutUtility.GetLastRect());
        }

        private static Texture GetStatusIcon(MessageType messageType) =>
            messageType switch
            {
                MessageType.Error => EditorGUIUtility.IconContent("console.erroricon").image,
                MessageType.Warning => EditorGUIUtility.IconContent("console.warnicon").image,
                MessageType.Info => EditorGUIUtility.IconContent("console.infoicon").image,
                _ => null
            };

        private static void DrawStatusAreaBorder(Rect rect)
        {
            const float borderWidth = 1f;
            var borderColor = StatusAreaBorderColor;
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, borderWidth), borderColor);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - borderWidth, rect.width, borderWidth), borderColor);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, borderWidth, rect.height), borderColor);
            EditorGUI.DrawRect(new Rect(rect.xMax - borderWidth, rect.y, borderWidth, rect.height), borderColor);
        }
    }
}