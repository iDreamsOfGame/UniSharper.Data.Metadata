// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System.Collections.Generic;
using System.Data;

namespace UniSharperEditor.Data.Metadata
{
    internal sealed class ExcelFileGroup
    {
        public string EntityName { get; set; }

        public string StructureFileName { get; set; }

        public int Index { get; set; }

        public List<string> FileNames { get; } = new();

        public List<DataTable> Tables { get; } = new();
    }
}