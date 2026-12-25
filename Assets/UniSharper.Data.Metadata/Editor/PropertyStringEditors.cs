// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System;
using System.Text;
using ReSharp.Extensions;
using UniSharper;

namespace UniSharperEditor.Data.Metadata
{
    /// <summary>
    /// The edit function of a property type. The function appends the generated script text of the
    /// entity property into <paramref name="stringBuilder"/>.
    /// </summary>
    internal delegate void PropertyStringEditDelegate(StringBuilder stringBuilder, EntityPropertyRawInfo rawInfo);

    /// <summary>
    /// Provides the edit functions for all special property types which need more than a plain
    /// auto-implemented property in the generated entity script. A property type which has no
    /// edit function falls back to a plain auto-implemented property.
    /// </summary>
    internal static class PropertyStringEditors
    {
        /// <summary>
        /// Tries to get the edit function of the property type. The dispatch is structural: the
        /// enum property type and the Unity types (including their arrays) are recognized by
        /// <see cref="PropertyTypeNames"/>, so a new Unity type is handled automatically once it
        /// is registered there.
        /// </summary>
        /// <param name="propertyType">The type string of the entity property.</param>
        /// <param name="editor">The edit function of the property type.</param>
        /// <returns>
        /// <c>true</c> if the property type has an edit function; otherwise <c>false</c>.
        /// </returns>
        public static bool TryGetEditor(string propertyType, out PropertyStringEditDelegate editor)
        {
            if (string.Equals(propertyType, PropertyTypeNames.Enum, StringComparison.Ordinal))
            {
                editor = EditEnum;
                return true;
            }

            if (PropertyTypeNames.IsUnityType(propertyType))
            {
                editor = EditUnityType;
                return true;
            }

            if (PropertyTypeNames.IsUnityTypeArray(propertyType))
            {
                editor = EditUnityTypeArray;
                return true;
            }

            editor = null;
            return false;
        }

        private static void EditEnum(StringBuilder stringBuilder, EntityPropertyRawInfo rawInfo)
        {
            // Add enum int value property
            stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.AutoImplementedProperty, rawInfo.Comment, PropertyTypeNames.Int32, rawInfo.PropertyName);

            stringBuilder.Append(PlayerEnvironment.WindowsNewLine)
                .Append(PlayerEnvironment.WindowsNewLine);

            // Add enum property
            stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.EnumProperty, rawInfo.Comment, rawInfo.EnumTypeName, rawInfo.EnumPropertyName, rawInfo.PropertyName);
        }

        private static void EditUnityType(StringBuilder stringBuilder, EntityPropertyRawInfo rawInfo)
        {
            var valuePropertyTypeName = rawInfo.UnityValuePropertyTypeName;
            var valuePropertyName = rawInfo.PropertyName;
            var propertyType = rawInfo.PropertyType;
            var propertyName = rawInfo.UnityPropertyName;
            var numberOfConstructorParameters = rawInfo.UnityConstructorParameterCount;

            // Add value property
            stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.AutoImplementedProperty, rawInfo.Comment, valuePropertyTypeName, valuePropertyName);

            stringBuilder.Append(PlayerEnvironment.WindowsNewLine)
                .Append(PlayerEnvironment.WindowsNewLine);

            // Add Unity type property
            var value = GenerateNewUnityTypeValueString(propertyType, valuePropertyName, numberOfConstructorParameters);
            stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.ExpressionBodiedGetterProperty, rawInfo.Comment, propertyType, propertyName, value);
        }

        private static void EditUnityTypeArray(StringBuilder stringBuilder, EntityPropertyRawInfo rawInfo)
        {
            var valuePropertyTypeName = rawInfo.UnityValuePropertyTypeName;
            var valuePropertyName = rawInfo.PropertyName;
            var propertyType = rawInfo.PropertyType;
            var propertyName = rawInfo.UnityPropertyName;

            // Add value property
            stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.AutoImplementedProperty, rawInfo.Comment, valuePropertyTypeName, valuePropertyName);

            stringBuilder.Append(PlayerEnvironment.WindowsNewLine)
                .Append(PlayerEnvironment.WindowsNewLine);

            // Add Unity type array property
            var value = GenerateTryParseArrayValueString(propertyType, propertyName, valuePropertyName);
            stringBuilder.AppendFormat(ScriptTemplate.ClassMemberFormatString.OnlyGetterProperty, rawInfo.Comment, propertyType, propertyName, value);
        }

        private static string GenerateNewUnityTypeValueString(string propertyType, string valuePropertyName, int numberOfConstructorParameters)
        {
            var valueStringBuilder = new StringBuilder("new ")
                .Append(propertyType)
                .Append('(');
            for (var i = 0; i < numberOfConstructorParameters; i++)
            {
                if (i > 0)
                    valueStringBuilder.Append(", ");

                valueStringBuilder.Append(valuePropertyName).Append('[').Append(i).Append(']');
            }

            valueStringBuilder.Append(')');
            return valueStringBuilder.ToString();
        }

        private static string GenerateTryParseArrayValueString(string propertyType, string propertyName, string valuePropertyName)
        {
            var fieldUnityType = propertyType.Replace("[]", string.Empty);
            var fieldName = propertyName.ToCamelCase();
            var valueStringBuilder = new StringBuilder();
            valueStringBuilder.Append("if (").Append(fieldName).Append("  == null)").Append(PlayerEnvironment.WindowsNewLine);
            valueStringBuilder.Append("\t\t\t\t\t").Append(fieldUnityType).Append("Utility.TryParseArray(").Append(valuePropertyName).Append(", out ").Append(fieldName).Append(");")
                .Append(PlayerEnvironment.WindowsNewLine)
                .Append(PlayerEnvironment.WindowsNewLine);
            valueStringBuilder.Append("\t\t\t\treturn ").Append(fieldName).Append(";");
            return valueStringBuilder.ToString();
        }
    }
}
