// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

namespace UniSharperEditor.Data.Metadata
{
    /// <summary>
    /// The result of generating metadata entity scripts.
    /// </summary>
    internal enum MetadataEntityScriptsGenerationResult
    {
        /// <summary>
        /// No metadata entity script needs to be generated.
        /// </summary>
        NothingChanged,

        /// <summary>
        /// Metadata entity scripts need to be processed, but the generated script contents are the same as the existing files.
        /// </summary>
        Unchanged,

        /// <summary>
        /// At least one metadata entity script was generated with changed content.
        /// </summary>
        Generated,

        /// <summary>
        /// Redundant metadata entity scripts were removed.
        /// </summary>
        RedundantFilesRemoved,

        /// <summary>
        /// Failed to generate metadata entity scripts.
        /// </summary>
        Failed,

        /// <summary>
        /// The Excel workbook files folder path is not valid.
        /// </summary>
        InvalidExcelWorkbookFilesFolderPath
    }
}
