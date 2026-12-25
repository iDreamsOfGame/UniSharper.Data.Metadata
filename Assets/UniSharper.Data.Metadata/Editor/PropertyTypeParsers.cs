// Copyright (c) Jerry Lee. All rights reserved. Licensed under the MIT License.
// See LICENSE in the project root for license information.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;

namespace UniSharperEditor.Data.Metadata.PropertyTypeConverters
{
    /// <summary>
    /// The parse function of a property type. The <paramref name="value"/> comes from the trimmed
    /// cell content of the data table, and the <paramref name="propertyInfo"/> carries the extra
    /// parameters required by specific property types (e.g. the enum value names).
    /// </summary>
    internal delegate object ParseDelegate(char arrayElementSeparator, string value, EntityPropertyRawInfo propertyInfo);

    /// <summary>
    /// Provides the parse functions for all supported property types. A parse function converts one
    /// raw cell value into the value object which matches the storage shape of the target property:
    /// plain scalars for built-in types, component arrays for Unity types, element arrays for
    /// array types.
    /// </summary>
    internal static class PropertyTypeParsers
    {
        /// <summary>
        /// The parse function of the string property type. An empty value is kept as it is, and a
        /// non-empty value is trimmed.
        /// </summary>
        public static readonly ParseDelegate String = (_, value, _) =>
            string.IsNullOrEmpty(value) ? value : value.Trim();

        /// <summary>
        /// The parse function of the boolean property type. A value which is empty or not a valid
        /// boolean literal maps to <c>false</c>.
        /// </summary>
        public static readonly ParseDelegate Boolean = (_, value, _) => ParseBoolean(value);

        /// <summary>
        /// The parse function of the enum property type. The value is mapped to the index of the
        /// enum value name list carried by <paramref name="propertyInfo"/>; an empty value maps to
        /// zero and an unknown value maps to minus one.
        /// </summary>
        public static readonly ParseDelegate Enum = (_, value, propertyInfo) =>
        {
            if (string.IsNullOrEmpty(value))
                return 0;

            var enumValues = propertyInfo.EnumValues ?? Array.Empty<string>();
            return Array.FindIndex(enumValues, enumValue => enumValue.Equals(value));
        };

        /// <summary>
        /// Creates the parse function for a number property type. The TryParse delegate of
        /// <typeparamref name="T"/> is compiled once and cached, so parsing one value is a direct
        /// delegate invocation without reflection.
        /// </summary>
        public static ParseDelegate Number<T>() => NumberParser<T>.Delegate;

        /// <summary>
        /// Creates the parse function for an array property type. The elements are split by the
        /// array element separator with empty entries removed, then parsed by
        /// <paramref name="parseElement"/>. An empty cell value maps to an empty array.
        /// </summary>
        public static ParseDelegate ArrayOf<T>(Func<string, T> parseElement)
        {
            return (arrayElementSeparator, value, _) =>
            {
                if (string.IsNullOrEmpty(value))
                    return Array.Empty<T>();

                var elements = value.Split(new[] { arrayElementSeparator }, StringSplitOptions.RemoveEmptyEntries);
                var result = new T[elements.Length];
                for (var i = 0; i < result.Length; i++)
                    result[i] = parseElement(elements[i]);

                return result;
            };
        }

        /// <summary>
        /// Creates the parse function for a Unity type property (e.g. Vector2, Color). The value is
        /// parsed into the Unity struct, then flattened into the array of its components.
        /// </summary>
        public static ParseDelegate UnityValue<T>(TryParseDelegate<T> tryParse, Func<T, object> componentSelector)
        {
            return (_, value, _) =>
            {
                tryParse(value, out var result);
                return componentSelector(result);
            };
        }

        /// <summary>
        /// Creates the parse function for a Unity type array property (e.g. Vector2[], Color[]).
        /// The elements are parsed by the Unity parse utility, then the components of every
        /// element are appended in order to build the flattened component array.
        /// </summary>
        public static ParseDelegate UnityArray<T, TComponent>(Func<string, string, T[]> parseArray, Action<T, List<TComponent>> appendComponents)
        {
            return (arrayElementSeparator, value, _) =>
            {
                var elements = parseArray(value, arrayElementSeparator.ToString());
                var components = new List<TComponent>(elements.Length * 4);
                foreach (var element in elements)
                    appendComponents(element, components);

                return components.ToArray();
            };
        }

        internal static bool ParseBoolean(string value)
        {
            return !string.IsNullOrEmpty(value) && bool.TryParse(value.Trim(), out var result) && result;
        }

        internal static T ParseNumber<T>(string value)
        {
            if (string.IsNullOrEmpty(value))
                return default;

            NumberParser<T>.TryParse(value.Trim(), GetNumberStyles(typeof(T)), CultureInfo.InvariantCulture, out var result);
            return result;
        }

        private static NumberStyles GetNumberStyles(Type type)
        {
            return Type.GetTypeCode(type) switch
            {
                TypeCode.Single or TypeCode.Double => NumberStyles.Float | NumberStyles.AllowThousands,
                TypeCode.Decimal => NumberStyles.Number,
                _ => NumberStyles.Integer
            };
        }

        // The TryParse signature of the UniSharper Unity type parse utilities.
        internal delegate bool TryParseDelegate<T>(string value, out T result);

        private delegate bool NumberTryParseDelegate<T>(string value,
            NumberStyles styles,
            IFormatProvider provider,
            out T result);

        // Builds the TryParse delegate for T once, so that per-value parsing is a direct
        // delegate invocation instead of uncached reflection (GetMethod + MethodBase.Invoke).
        private static class NumberParser<T>
        {
            public static readonly ParseDelegate Delegate = (_, value, _) => ParseNumber<T>(value);

            public static readonly NumberTryParseDelegate<T> TryParse = Create();

            private static NumberTryParseDelegate<T> Create()
            {
                var targetType = typeof(T);
                var method = targetType.GetMethod("TryParse",
                    new[]
                    {
                        typeof(string), typeof(NumberStyles), typeof(IFormatProvider), targetType.MakeByRefType()
                    });

                if (method == null)
                    return Fallback;

                var value = Expression.Parameter(typeof(string), "value");
                var styles = Expression.Parameter(typeof(NumberStyles), "styles");
                var provider = Expression.Parameter(typeof(IFormatProvider), "provider");
                var result = Expression.Parameter(targetType.MakeByRefType(), "result");

                return Expression.Lambda<NumberTryParseDelegate<T>>(
                        Expression.Call(method, value, styles, provider, result),
                        value,
                        styles,
                        provider,
                        result)
                    .Compile();
            }

            private static bool Fallback(string value,
                NumberStyles styles,
                IFormatProvider provider,
                out T result)
            {
                result = default;
                return false;
            }
        }
    }
}