// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

namespace UniSharperEditor.Data.Metadata
{
    /// <summary>
    /// The raw information struct of metadata entity property.
    /// </summary>
    internal readonly struct EntityPropertyRawInfo
    {
        public EntityPropertyRawInfo(int column,
            string comment,
            string propertyType,
            string propertyName,
            params object[] parameters)
        {
            Column = column;
            Comment = comment;
            PropertyType = propertyType;
            PropertyName = propertyName;
            Parameters = parameters;
        }

        /// <summary>
        /// The index of column in Excel data table.
        /// </summary>
        public int Column { get; }

        /// <summary>
        /// The comment content of entity property.
        /// </summary>
        public string Comment { get; }

        /// <summary>
        /// The type string of entity property.
        /// </summary>
        public string PropertyType { get; }

        /// <summary>
        /// The name of entity property.
        /// </summary>
        public string PropertyName { get; }

        /// <summary>
        /// The parameters.
        /// </summary>
        public object[] Parameters { get; }

        /// <summary>
        /// The name of the public enum-typed property, only available when the property type is
        /// <see cref="PropertyTypeNames.Enum"/>; otherwise <c>null</c>.
        /// </summary>
        public string EnumPropertyName => Parameters is { Length: > 0 } ? Parameters[0] as string : null;

        /// <summary>
        /// The enum type name of the property, only available when the property type is
        /// <see cref="PropertyTypeNames.Enum"/>; otherwise <c>null</c>.
        /// </summary>
        public string EnumTypeName => Parameters is { Length: > 1 } ? Parameters[1] as string : null;

        /// <summary>
        /// The value property type name of the property (e.g. <c>float[]</c>), only available when
        /// the property is a Unity type or a Unity type array; otherwise <c>null</c>.
        /// </summary>
        public string UnityValuePropertyTypeName => Parameters is { Length: > 0 } ? Parameters[0] as string : null;

        /// <summary>
        /// The name of the public Unity-typed property, only available when the property is a
        /// Unity type or a Unity type array; otherwise <c>null</c>.
        /// </summary>
        public string UnityPropertyName => Parameters is { Length: > 1 } ? Parameters[1] as string : null;

        /// <summary>
        /// The number of constructor parameters of the Unity type, only available when the
        /// property is a Unity type; otherwise <c>0</c>.
        /// </summary>
        public int UnityConstructorParameterCount
            => Parameters is { Length: > 2 } && Parameters[2] is int count ? count : 0;

        /// <summary>
        /// The enum value names of the property, only available when the property type is
        /// <see cref="PropertyTypeNames.Enum"/>; otherwise <c>null</c>.
        /// </summary>
        public string[] EnumValues => Parameters is { Length: > 2 } ? Parameters[2] as string[] : null;
        
        /// <summary>
        /// Creates the raw info of an enum-typed property. The property name is suffixed with
        /// <c>Value</c> and the enum type name is derived as <c>{propertyName}Enum</c>.
        /// </summary>
        public static EntityPropertyRawInfo CreateEnum(int column, string comment, string propertyType, string propertyName, string[] enumValues)
            => new(column, comment, propertyType, $"{propertyName}Value", propertyName, $"{propertyName}Enum", enumValues);

        /// <summary>
        /// Creates the raw info of a Unity-typed property (including its array form). The property
        /// name is suffixed with <c>Value</c> and the original name is kept in the parameters for
        /// the public Unity-typed property.
        /// </summary>
        public static EntityPropertyRawInfo CreateUnityValue(int column, string comment, string propertyType, string propertyName, string valuePropertyTypeName, int numberOfConstructorParameters)
            => new(column, comment, propertyType, $"{propertyName}Value", valuePropertyTypeName, propertyName, numberOfConstructorParameters);
    }
}