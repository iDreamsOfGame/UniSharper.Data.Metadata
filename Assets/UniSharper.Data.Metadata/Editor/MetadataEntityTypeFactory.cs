// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UniSharper.Data.Metadata;
using UniSharperEditor.Data.Metadata.PropertyRawInfoEditors;

namespace UniSharperEditor.Data.Metadata
{
    /// <summary>
    /// Creates metadata entity types dynamically by using C# Reflection.Emit.
    /// </summary>
    internal static class MetadataEntityTypeFactory
    {
        private static readonly Dictionary<string, Type> PropertyTypeMap = new()
        {
            { PropertyTypeNames.String, typeof(string) },
            { PropertyTypeNames.Boolean, typeof(bool) },
            { PropertyTypeNames.Byte, typeof(byte) },
            { PropertyTypeNames.SByte, typeof(sbyte) },
            { PropertyTypeNames.Decimal, typeof(decimal) },
            { PropertyTypeNames.Double, typeof(double) },
            { PropertyTypeNames.Single, typeof(float) },
            { PropertyTypeNames.Int32, typeof(int) },
            { PropertyTypeNames.UInt32, typeof(uint) },
            { PropertyTypeNames.Int64, typeof(long) },
            { PropertyTypeNames.UInt64, typeof(ulong) },
            { PropertyTypeNames.Int16, typeof(short) },
            { PropertyTypeNames.UInt16, typeof(ushort) }
        };

        /// <summary>
        /// Creates a dynamic module builder to hold the dynamically generated entity types.
        /// </summary>
        internal static ModuleBuilder CreateModuleBuilder()
        {
            var assemblyName = new AssemblyName($"{typeof(MetadataEntityTypeFactory).FullName}.{Guid.NewGuid():N}");
            var assemblyBuilder = AssemblyBuilder.DefineDynamicAssembly(assemblyName, AssemblyBuilderAccess.Run);
            return assemblyBuilder.DefineDynamicModule(assemblyName.Name);
        }

        /// <summary>
        /// Creates a metadata entity type with the specified type name and property definitions.
        /// </summary>
        internal static Type CreateEntityType(ModuleBuilder moduleBuilder, string entityTypeName, IList<EntityPropertyRawInfo> rawInfoList)
        {
            var typeBuilder = moduleBuilder.DefineType(entityTypeName, TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed, typeof(MetadataEntity));

            foreach (var rawInfo in rawInfoList)
            {
                var propertyType = ResolvePropertyType(rawInfo);
                AddAutoImplementedProperty(typeBuilder, rawInfo.PropertyName, propertyType);
            }

            return typeBuilder.CreateType();
        }

        private static void AddAutoImplementedProperty(TypeBuilder typeBuilder, string propertyName, Type propertyType)
        {
            var fieldBuilder = typeBuilder.DefineField($"<{propertyName}>k__BackingField", propertyType, FieldAttributes.Private);
            var propertyBuilder = typeBuilder.DefineProperty(propertyName, PropertyAttributes.None, propertyType, Type.EmptyTypes);

            var getterMethodBuilder = typeBuilder.DefineMethod($"get_{propertyName}",
                MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                propertyType,
                Type.EmptyTypes);

            var ilGenerator = getterMethodBuilder.GetILGenerator();
            ilGenerator.Emit(OpCodes.Ldarg_0);
            ilGenerator.Emit(OpCodes.Ldfld, fieldBuilder);
            ilGenerator.Emit(OpCodes.Ret);

            var setterMethodBuilder = typeBuilder.DefineMethod($"set_{propertyName}",
                MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
                typeof(void),
                new[] { propertyType });

            ilGenerator = setterMethodBuilder.GetILGenerator();
            ilGenerator.Emit(OpCodes.Ldarg_0);
            ilGenerator.Emit(OpCodes.Ldarg_1);
            ilGenerator.Emit(OpCodes.Stfld, fieldBuilder);
            ilGenerator.Emit(OpCodes.Ret);

            propertyBuilder.SetGetMethod(getterMethodBuilder);
            propertyBuilder.SetSetMethod(setterMethodBuilder);
        }

        private static Type ResolvePropertyType(EntityPropertyRawInfo rawInfo)
        {
            var propertyType = rawInfo.PropertyType;
            var rawInfoEditor = PropertyRawInfoEditorFactory.Instance.GetInstance(propertyType);

            // The Unity type property is stored as the array of its value property type, e.g. float[] for Vector2.
            if (rawInfoEditor is UnityTypeRawInfoEditor)
                return GetPropertyType(rawInfo.Parameters[0] as string);

            // The enum property is stored as the index of its enum value list.
            if (propertyType.Equals(PropertyTypeNames.Enum))
                return typeof(int);

            return GetPropertyType(propertyType);
        }

        private static Type GetPropertyType(string propertyTypeString)
        {
            if (PropertyTypeMap.TryGetValue(propertyTypeString, out var propertyType))
                return propertyType;

            if (propertyTypeString.EndsWith("[]", StringComparison.Ordinal)
                && PropertyTypeMap.TryGetValue(propertyTypeString.Substring(0, propertyTypeString.Length - 2), out var elementType))
                return elementType.MakeArrayType();

            throw new NotSupportedException($"Property type '{propertyTypeString}' is not supported!");
        }
    }
}
