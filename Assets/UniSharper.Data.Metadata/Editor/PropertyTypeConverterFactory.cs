// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System.Collections.Generic;
using UniSharper.Extensions;
using UniSharperEditor.Data.Metadata.PropertyTypeConverters;
using UnityEngine;
using ColorUtility = UniSharper.Extensions.ColorUtility;
using Color32Utility = UniSharper.Extensions.Color32Utility;

namespace UniSharperEditor.Data.Metadata
{
    /// <summary>
    /// The registry of the parse functions of all supported property types. Every property type
    /// name maps to one parse delegate (see PropertyTypeConverters.ParseDelegate), which converts a
    /// raw cell value into the value object of the target property. All parse delegates are created
    /// once here, so parsing one cell value is a dictionary lookup followed by a direct invocation.
    /// </summary>
    internal static class PropertyTypeConverterFactory
    {
        private static readonly Dictionary<string, ParseDelegate> Parsers = new()
        {
            { PropertyTypeNames.String, PropertyTypeParsers.String },
            { PropertyTypeNames.Boolean, PropertyTypeParsers.Boolean },
            { PropertyTypeNames.Byte, PropertyTypeParsers.Number<byte>() },
            { PropertyTypeNames.SByte, PropertyTypeParsers.Number<sbyte>() },
            { PropertyTypeNames.Decimal, PropertyTypeParsers.Number<decimal>() },
            { PropertyTypeNames.Double, PropertyTypeParsers.Number<double>() },
            { PropertyTypeNames.Single, PropertyTypeParsers.Number<float>() },
            { PropertyTypeNames.Int32, PropertyTypeParsers.Number<int>() },
            { PropertyTypeNames.UInt32, PropertyTypeParsers.Number<uint>() },
            { PropertyTypeNames.Int64, PropertyTypeParsers.Number<long>() },
            { PropertyTypeNames.UInt64, PropertyTypeParsers.Number<ulong>() },
            { PropertyTypeNames.Int16, PropertyTypeParsers.Number<short>() },
            { PropertyTypeNames.UInt16, PropertyTypeParsers.Number<ushort>() },
            { PropertyTypeNames.Enum, PropertyTypeParsers.Enum },
            { PropertyTypeNames.UnityVector2, PropertyTypeParsers.UnityValue<Vector2>(Vector2Utility.TryParse, v => new[] { v.x, v.y }) },
            { PropertyTypeNames.UnityVector2Int, PropertyTypeParsers.UnityValue<Vector2Int>(Vector2IntUtility.TryParse, v => new[] { v.x, v.y }) },
            { PropertyTypeNames.UnityVector3, PropertyTypeParsers.UnityValue<Vector3>(Vector3Utility.TryParse, v => new[] { v.x, v.y, v.z }) },
            { PropertyTypeNames.UnityVector3Int, PropertyTypeParsers.UnityValue<Vector3Int>(Vector3IntUtility.TryParse, v => new[] { v.x, v.y, v.z }) },
            { PropertyTypeNames.UnityVector4, PropertyTypeParsers.UnityValue<Vector4>(Vector4Utility.TryParse, v => new[] { v.x, v.y, v.z, v.w }) },
            { PropertyTypeNames.UnityRangeInt, PropertyTypeParsers.UnityValue<RangeInt>(RangeIntUtility.TryParse, v => new[] { v.start, v.length }) },
            { PropertyTypeNames.UnityQuaternion, PropertyTypeParsers.UnityValue<Quaternion>(QuaternionUtility.TryParse, v => new[] { v.x, v.y, v.z, v.w }) },
            { PropertyTypeNames.UnityRect, PropertyTypeParsers.UnityValue<Rect>(RectUtility.TryParse, v => new[] { v.x, v.y, v.width, v.height }) },
            { PropertyTypeNames.UnityRectInt, PropertyTypeParsers.UnityValue<RectInt>(RectIntUtility.TryParse, v => new[] { v.x, v.y, v.width, v.height }) },
            { PropertyTypeNames.UnityColor, PropertyTypeParsers.UnityValue<Color>(ColorUtility.TryParse, v => new[] { v.r, v.g, v.b, v.a }) },
            { PropertyTypeNames.UnityColor32, PropertyTypeParsers.UnityValue<Color32>(Color32Utility.TryParse, v => new[] { v.r, v.g, v.b, v.a }) },
            { PropertyTypeNames.StringArray, PropertyTypeParsers.ArrayOf(element => element) },
            { PropertyTypeNames.BooleanArray, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseBoolean) },
            { PropertyTypeNames.ByteArray, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<byte>) },
            { PropertyTypeNames.SByteArray, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<sbyte>) },
            { PropertyTypeNames.DecimalArray, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<decimal>) },
            { PropertyTypeNames.DoubleArray, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<double>) },
            { PropertyTypeNames.SingleArray, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<float>) },
            { PropertyTypeNames.Int32Array, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<int>) },
            { PropertyTypeNames.UInt32Array, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<uint>) },
            { PropertyTypeNames.Int64Array, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<long>) },
            { PropertyTypeNames.UInt64Array, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<ulong>) },
            { PropertyTypeNames.Int16Array, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<short>) },
            { PropertyTypeNames.UInt16Array, PropertyTypeParsers.ArrayOf(PropertyTypeParsers.ParseNumber<ushort>) },
            {
                PropertyTypeNames.UnityVector2Array, PropertyTypeParsers.UnityArray<Vector2, float>(Vector2Utility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.x);
                        list.Add(v.y);
                    })
            },
            {
                PropertyTypeNames.UnityVector2IntArray, PropertyTypeParsers.UnityArray<Vector2Int, int>(Vector2IntUtility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.x);
                        list.Add(v.y);
                    })
            },
            {
                PropertyTypeNames.UnityVector3Array, PropertyTypeParsers.UnityArray<Vector3, float>(Vector3Utility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.x);
                        list.Add(v.y);
                        list.Add(v.z);
                    })
            },
            {
                PropertyTypeNames.UnityVector3IntArray, PropertyTypeParsers.UnityArray<Vector3Int, int>(Vector3IntUtility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.x);
                        list.Add(v.y);
                        list.Add(v.z);
                    })
            },
            {
                PropertyTypeNames.UnityVector4Array, PropertyTypeParsers.UnityArray<Vector4, float>(Vector4Utility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.x);
                        list.Add(v.y);
                        list.Add(v.z);
                        list.Add(v.w);
                    })
            },
            {
                PropertyTypeNames.UnityRangeIntArray, PropertyTypeParsers.UnityArray<RangeInt, int>(RangeIntUtility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.start);
                        list.Add(v.length);
                    })
            },
            {
                PropertyTypeNames.UnityQuaternionArray, PropertyTypeParsers.UnityArray<Quaternion, float>(QuaternionUtility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.x);
                        list.Add(v.y);
                        list.Add(v.z);
                        list.Add(v.w);
                    })
            },
            {
                PropertyTypeNames.UnityRectArray, PropertyTypeParsers.UnityArray<Rect, float>(RectUtility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.x);
                        list.Add(v.y);
                        list.Add(v.width);
                        list.Add(v.height);
                    })
            },
            {
                PropertyTypeNames.UnityRectIntArray, PropertyTypeParsers.UnityArray<RectInt, int>(RectIntUtility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.x);
                        list.Add(v.y);
                        list.Add(v.width);
                        list.Add(v.height);
                    })
            },
            {
                PropertyTypeNames.UnityColorArray, PropertyTypeParsers.UnityArray<Color, float>(ColorUtility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.r);
                        list.Add(v.g);
                        list.Add(v.b);
                        list.Add(v.a);
                    })
            },
            {
                PropertyTypeNames.UnityColor32Array, PropertyTypeParsers.UnityArray<Color32, byte>(Color32Utility.ParseArray,
                    (v, list) =>
                    {
                        list.Add(v.r);
                        list.Add(v.g);
                        list.Add(v.b);
                        list.Add(v.a);
                    })
            }
        };

        /// <summary>
        /// Gets the parse delegate of the specified property type.
        /// </summary>
        /// <param name="propertyType">The type string of the entity property.</param>
        /// <returns>The parse delegate, or <c>null</c> if the property type is not supported.</returns>
        internal static ParseDelegate GetParser(string propertyType)
        {
            return propertyType != null && Parsers.TryGetValue(propertyType, out var parser) ? parser : null;
        }
    }
}