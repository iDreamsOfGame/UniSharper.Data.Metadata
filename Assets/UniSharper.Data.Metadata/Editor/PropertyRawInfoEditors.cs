// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System;
using System.Collections.Generic;
using System.Data;

namespace UniSharperEditor.Data.Metadata
{
    /// <summary>
    /// The edit function of a property type. The function creates the <see cref="EntityPropertyRawInfo"/>
    /// of the entity property with the extra parameters derived from the Excel data table.
    /// </summary>
    internal delegate EntityPropertyRawInfo PropertyRawInfoEditDelegate(ExcelDataParseOptions options,
        DataTable dataTable,
        int column,
        string comment,
        string propertyType,
        string propertyName);

    /// <summary>
    /// Provides the edit functions for all special property types whose raw info needs more than
    /// the plain property definition in the Excel worksheet. A property type which has no edit
    /// function falls back to a plain <see cref="EntityPropertyRawInfo"/>. The dispatch is
    /// structural: the enum property type and the Unity types (including their arrays) are
    /// recognized by <see cref="PropertyTypeNames"/>, so a new Unity type is handled automatically
    /// once it is registered there.
    /// </summary>
    internal static class PropertyRawInfoEditors
    {
        /// <summary>
        /// Tries to get the edit function of the property type.
        /// </summary>
        /// <param name="propertyType">The type string of the entity property.</param>
        /// <param name="editor">The edit function of the property type.</param>
        /// <returns>
        /// <c>true</c> if the property type has an edit function; otherwise <c>false</c>.
        /// </returns>
        public static bool TryGetEditor(string propertyType, out PropertyRawInfoEditDelegate editor)
        {
            if (string.Equals(propertyType, PropertyTypeNames.Enum, StringComparison.Ordinal))
            {
                editor = EditEnum;
                return true;
            }

            if (PropertyTypeNames.IsUnityType(propertyType) || PropertyTypeNames.IsUnityTypeArray(propertyType))
            {
                editor = EditUnityType;
                return true;
            }

            editor = null;
            return false;
        }

        private static EntityPropertyRawInfo EditEnum(ExcelDataParseOptions options,
            DataTable dataTable,
            int column,
            string comment,
            string propertyType,
            string propertyName)
        {
            var enumValues = new List<string> { "None" };
            var seenValues = new HashSet<string>(enumValues);
            var rows = dataTable.Rows;
            for (var row = options.EntityDataStartingRowIndex; row < rows.Count; row++)
            {
                var enumValue = rows[row][column].ToString().Trim();

                if (!string.IsNullOrEmpty(enumValue) && seenValues.Add(enumValue))
                    enumValues.Add(enumValue);
            }

            return EntityPropertyRawInfo.CreateEnum(column, comment, propertyType, propertyName, enumValues.ToArray());
        }

        private static EntityPropertyRawInfo EditUnityType(ExcelDataParseOptions options,
            DataTable dataTable,
            int column,
            string comment,
            string propertyType,
            string propertyName)
        {
            var unityType = PropertyTypeNames.IsUnityTypeArray(propertyType) ? propertyType[..^2] : propertyType;
            var (valuePropertyTypeName, numberOfConstructorParameters) = GetUnityTypeDescriptor(unityType);
            return EntityPropertyRawInfo.CreateUnityValue(column, comment, propertyType, propertyName, valuePropertyTypeName, numberOfConstructorParameters);
        }

        private static (string ValuePropertyTypeName, int NumberOfConstructorParameters) GetUnityTypeDescriptor(string unityType)
            => unityType switch
            {
                PropertyTypeNames.UnityVector2 => (PropertyTypeNames.SingleArray, 2),
                PropertyTypeNames.UnityVector2Int => (PropertyTypeNames.Int32Array, 2),
                PropertyTypeNames.UnityVector3 => (PropertyTypeNames.SingleArray, 3),
                PropertyTypeNames.UnityVector3Int => (PropertyTypeNames.Int32Array, 3),
                PropertyTypeNames.UnityVector4 => (PropertyTypeNames.SingleArray, 4),
                PropertyTypeNames.UnityRangeInt => (PropertyTypeNames.Int32Array, 2),
                PropertyTypeNames.UnityQuaternion => (PropertyTypeNames.SingleArray, 4),
                PropertyTypeNames.UnityRect => (PropertyTypeNames.SingleArray, 4),
                PropertyTypeNames.UnityRectInt => (PropertyTypeNames.Int32Array, 4),
                PropertyTypeNames.UnityColor => (PropertyTypeNames.SingleArray, 4),
                PropertyTypeNames.UnityColor32 => (PropertyTypeNames.ByteArray, 4),
                _ => (null, 0)
            };
    }
}
