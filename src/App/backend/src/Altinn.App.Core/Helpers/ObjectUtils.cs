using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Serialization;

namespace Altinn.App.Core.Helpers;

/// <summary>
/// Utilities for working with model instances
/// </summary>
public static partial class ObjectUtils
{
    /// <summary>
    /// Set empty Guid properties named "AltinnRowId" to a new random guid
    /// </summary>
    /// <param name="model">The object to mutate</param>
    /// <param name="depth">Remaining recursion depth. To prevent infinite recursion we stop prepeation after this depth. (default matches json serialization)</param>
    public static void InitializeAltinnRowId(object model, int depth = 64)
    {
        ArgumentNullException.ThrowIfNull(model);
        var type = model.GetType();
        if (depth < 0)
        {
            throw new Exception(
                $"Recursion depth exceeded. {type.Name} in {type.Namespace} likely causes infinite recursion."
            );
        }

        if (type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return; // System.DateTime.Now causes infinite recursion, and we shuldn't recurse into system types anyway.
        }

        foreach (var prop in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (PropertyIsAltinnRowGuid(prop))
            {
                var value = (Guid)(prop.GetValue(model) ?? Guid.Empty);
                if (value == Guid.Empty)
                {
                    // Initialize empty Guid with new random value
                    prop.SetValue(model, Guid.NewGuid());
                }
            }
            else if (prop.PropertyType.IsGenericType && prop.PropertyType.GetGenericTypeDefinition() == typeof(List<>))
            {
                var value = prop.GetValue(model);
                if (value is not null)
                {
                    foreach (var item in (IList)value)
                    {
                        // Recurse into values of a list
                        if (item is not null)
                        {
                            InitializeAltinnRowId(item, depth - 1);
                        }
                    }
                }
            }
            // property does not have an index parameter, nor is a value type, thus we should recurse into the property
            else if (prop.GetIndexParameters().Length == 0)
            {
                var value = prop.GetValue(model);

                // continue recursion over all properties that are not null or value types
                if (value is not null)
                {
                    InitializeAltinnRowId(value, depth - 1);
                }
            }
        }
    }

    /// <summary>
    /// Xml serialization-deserialization does not preserve all properties, and we sometimes need
    /// to know how it looks when it comes back from storage.
    /// </summary>
    /// <remarks>
    /// * Initialize all <see cref="List{T}"/> properties that are null, and give a list that `ShouldSerialize{PropertyName}`
    ///   leaves out the items a new object has in it. A stored list keeps its items, although XmlSerializer reads them
    ///   into the list a new object has, after any items from an initializer. Adding those items here would also store
    ///   them, so that each round trip adds them again and serializing the same model would not give the same XML
    /// * Remove null items from a stored list that XmlSerializer does not write as `xsi:nil`, which is a list with
    ///   `[XmlElement]` or `[XmlArrayItem(IsNullable = false)]` of a reference type
    /// * Treat arrays as lists, except that an array with `[XmlElement]` and no items is read back as null, even when
    ///   a new object has items in it
    /// * Give a `DateTime` written with `DataType = "date"` the value it is read back as: midnight of its date, with
    ///   an unspecified kind
    /// * Ensure that all string properties with `[XmlTextAttribute]` that are empty or whitespace are set to null
    /// * Replace characters that XML can not hold in strings, also in `List&lt;string&gt;` and `string[]`, with U+FFFD
    /// * If a class has `[XmlTextAttribute]` and no value, set the parent property to null (if the other properties has [BindNever] attribute)
    /// * If a property is left out of the XML, set it to the value it has in a new object, because deserialization never
    ///   calls its setter. That is when its `ShouldSerialize{PropertyName}` method returns false, its `{PropertyName}Specified`
    ///   member is false, it equals its `[DefaultValue]`, or it is null and not written as `xsi:nil`, as nullable value
    ///   types and `[XmlElement(IsNullable = true)]` properties are
    /// * Properties that are not stored keep their value, and the objects in them are not prepared: those with
    ///   `[XmlIgnore]`, and those other than lists without a public setter, which XmlSerializer does not write
    /// </remarks>
    /// <param name="model">The object to mutate</param>
    /// <param name="depth">Remaining recursion depth. To prevent infinite recursion we stop prepeation after this depth. (default matches json serialization)</param>
    public static void PrepareModelForXmlStorage(object model, int depth = 64)
    {
        ArgumentNullException.ThrowIfNull(model);
        var type = model.GetType();
        if (depth < 0)
        {
            throw new Exception(
                $"Recursion depth exceeded. {type.Name} in {type.Namespace} likely causes infinite recursion."
            );
        }

        if (type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return;
        }

        var metadata = _xmlTypeMetadata.GetOrAdd(type, XmlTypeMetadata.Create);
        object? newInstance = null;
        var newInstanceCreated = false;
        object? GetNewInstance()
        {
            if (!newInstanceCreated)
            {
                newInstanceCreated = true;
                // XmlSerializer reads back through the public parameterless constructor, also for a type with
                // required members, which only the compiler enforces
                newInstance = type.GetConstructor(Type.EmptyTypes) is not null ? Activator.CreateInstance(type) : null;
            }
            return newInstance;
        }

        foreach (var prop in metadata.Properties)
        {
            if (!prop.IsStored)
            {
                // Not in the XML, so storing and reading back leave its value in memory as it is
                continue;
            }

            if (prop.IsList)
            {
                PrepareListForXmlStorage(model, prop, GetNewInstance, depth);
                continue;
            }

            var value = prop.Property.GetValue(model);
            if (ResetIfLeftOutOfXml(model, prop, value, GetNewInstance) || value is null)
            {
                // Reading the XML back leaves the property as it is in a new object, so it needs no more steps
                continue;
            }

            if (prop.IsArray)
            {
                PrepareArrayItems(model, prop, (Array)value, depth);
                // Removing null items can leave an array with [XmlElement] empty, which is not written
                ResetIfLeftOutOfXml(model, prop, prop.Property.GetValue(model), GetNewInstance);
                continue;
            }

            if (
                prop.IsDate
                && value is DateTime date
                && (date.TimeOfDay != TimeSpan.Zero || date.Kind != DateTimeKind.Unspecified)
            )
            {
                // XmlSerializer writes only the date and reads it back as midnight, with an unspecified kind
                prop.Property.SetValue(model, new DateTime(date.Year, date.Month, date.Day));
                continue;
            }

            if (value is string s)
            {
                if (prop.IsXmlText && string.IsNullOrWhiteSpace(s))
                {
                    // Ensure empty strings are set to null
                    prop.Property.SetValue(model, null);
                }
                else if (prop.HasPublicSetter)
                {
                    // If a property doesn't have a setter, it hopefully doesn't have user input,
                    // and therefore it far less likely to have invalid XML chars. If that were the case
                    // we will still just error out when serializing to XML
                    var replaced = XmlInvalidCharsRegex().Replace(s, "\uFFFD"); // \uFFFD is the unicode replacement character �
                    if (replaced != s)
                    {
                        prop.Property.SetValue(model, replaced);
                    }
                }
            }

            // continue recursion over all properties that are NOT null or value types
            PrepareModelForXmlStorage(value, depth - 1);

            // The steps above can set the property to null or make ShouldSerialize return false
            ResetIfLeftOutOfXml(model, prop, prop.Property.GetValue(model), GetNewInstance);
        }
    }

    // Regex copied from: https://stackoverflow.com/a/961504
    // Which is based on spec: https://www.w3.org/TR/xml/#charsets
    [GeneratedRegex(
        @"(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]|[\uD800-\uDBFF](?![\uDC00-\uDFFF])|[\x00-\x08\x0B\x0C\x0E-\x1F\x7F-\x9F\uFEFF\uFFFE\uFFFF]"
    )]
    private static partial Regex XmlInvalidCharsRegex();

    private static readonly ConcurrentDictionary<Type, XmlTypeMetadata> _xmlTypeMetadata = new();

    /// <summary>
    /// What <see cref="PrepareModelForXmlStorage"/> needs to know about a type, found with reflection once per type.
    /// It holds only metadata and constants, never values that are written to a model, since those must be new for
    /// each model.
    /// </summary>
    private sealed class XmlTypeMetadata
    {
        /// <summary>Public instance properties without index parameters, in reflection order</summary>
        public required XmlPropertyMetadata[] Properties { get; init; }

        public static XmlTypeMetadata Create(Type type)
        {
            return new XmlTypeMetadata
            {
                Properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .Where(p => p.GetIndexParameters().Length == 0)
                    .Select(p => XmlPropertyMetadata.Create(type, p))
                    .ToArray(),
            };
        }
    }

    private sealed class XmlPropertyMetadata
    {
        public required PropertyInfo Property { get; init; }

        /// <summary>Whether the property is a <see cref="List{T}"/></summary>
        public required bool IsList { get; init; }

        /// <summary>Whether the property is a one-dimensional array, other than <c>byte[]</c>, which is base64</summary>
        public required bool IsArray { get; init; }

        /// <summary>
        /// Whether the property is an array with <c>[XmlElement]</c>, whose items are elements of the parent, so that
        /// an empty array is not written
        /// </summary>
        public required bool IsFlatArray { get; init; }

        /// <summary>Whether the property is a <c>DateTime</c> written with <c>DataType = "date"</c></summary>
        public required bool IsDate { get; init; }

        /// <summary>
        /// Whether XmlSerializer writes the property: it has no <c>[XmlIgnore]</c>, and it is a list or has a public
        /// setter. XmlSerializer adds a get-only list's items to the list, but leaves out other get-only properties.
        /// </summary>
        public required bool IsStored { get; init; }

        public required bool IsXmlText { get; init; }

        public required bool HasPublicSetter { get; init; }

        /// <summary>The <c>ShouldSerialize{Name}()</c> method</summary>
        public required MethodInfo? ShouldSerialize { get; init; }

        /// <summary>The public bool <c>{Name}Specified</c> property</summary>
        public required PropertyInfo? SpecifiedProperty { get; init; }

        /// <summary>The public bool <c>{Name}Specified</c> field, when there is no such property</summary>
        public required FieldInfo? SpecifiedField { get; init; }

        /// <summary>
        /// The <see cref="DefaultValueAttribute"/> value converted to the property type, or null. It is only compared
        /// with, never written to a model, so sharing it between models is safe.
        /// </summary>
        public required object? DefaultValue { get; init; }

        /// <summary>
        /// Whether XmlSerializer keeps a null value through a round trip: it writes nullable value types and elements
        /// with <c>IsNullable = true</c> as <c>xsi:nil</c>.
        /// </summary>
        public required bool KeepsNull { get; init; }

        /// <summary>
        /// For a list or an array, whether XmlSerializer writes a null item as <c>xsi:nil</c>, so that it is read back. A list with
        /// <c>[XmlElement]</c> writes its items as elements of the parent, and leaves null items out unless
        /// <c>IsNullable = true</c>. Other lists write them as <c>xsi:nil</c> unless
        /// <c>[XmlArrayItem(IsNullable = false)]</c>. Items of nullable value types are always written as <c>xsi:nil</c>.
        /// </summary>
        public required bool KeepsNullItems { get; init; }

        public static XmlPropertyMetadata Create(Type type, PropertyInfo prop)
        {
            var isList =
                prop.PropertyType.IsGenericType && prop.PropertyType.GetGenericTypeDefinition() == typeof(List<>);
            var isArray =
                prop.PropertyType.IsArray
                && prop.PropertyType.GetArrayRank() == 1
                && prop.PropertyType != typeof(byte[]);
            var itemType =
                isList ? prop.PropertyType.GetGenericArguments()[0]
                : isArray ? prop.PropertyType.GetElementType()
                : null;
            var elementAttributes = prop.GetCustomAttributes<XmlElementAttribute>().ToArray();
            var isDate =
                (Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType) == typeof(DateTime)
                && (
                    elementAttributes.Any(a => a.DataType == "date")
                    || prop.GetCustomAttribute<XmlAttributeAttribute>()?.DataType == "date"
                    || prop.GetCustomAttribute<XmlTextAttribute>()?.DataType == "date"
                );
            var specifiedName = $"{prop.Name}Specified";
            var specifiedProperty =
                type.GetProperty(specifiedName, BindingFlags.Instance | BindingFlags.Public)
                    is { CanRead: true } candidate
                && candidate.PropertyType == typeof(bool)
                && candidate.GetIndexParameters().Length == 0
                    ? candidate
                    : null;
            var specifiedField =
                specifiedProperty is null
                && type.GetField(specifiedName, BindingFlags.Instance | BindingFlags.Public) is { } field
                && field.FieldType == typeof(bool)
                    ? field
                    : null;

            return new XmlPropertyMetadata
            {
                Property = prop,
                IsList = isList,
                IsArray = isArray,
                IsFlatArray = isArray && elementAttributes.Length > 0,
                IsDate = isDate,
                IsStored = !prop.IsDefined(typeof(XmlIgnoreAttribute)) && (isList || prop.SetMethod is not null),
                IsXmlText = prop.IsDefined(typeof(XmlTextAttribute)),
                HasPublicSetter = prop.SetMethod is not null,
                ShouldSerialize = GetShouldSerialize(prop),
                SpecifiedProperty = specifiedProperty,
                SpecifiedField = specifiedField,
                DefaultValue = GetDefaultValue(prop),
                // An array with [XmlElement] has no element of its own to write as xsi:nil
                KeepsNull = isArray
                    ? elementAttributes.Length == 0 && prop.GetCustomAttribute<XmlArrayAttribute>()?.IsNullable == true
                    : Nullable.GetUnderlyingType(prop.PropertyType) is not null
                        || elementAttributes.Any(a => a.IsNullable),
                KeepsNullItems = itemType is not null && KeepsNullItemsThroughXml(prop, itemType, elementAttributes),
            };
        }

        /// <summary>
        /// The <c>ShouldSerialize{Name}()</c> method, found as XmlSerializer finds it: the public parameterless one,
        /// seen from the type that declares the property. A method hidden with <c>new</c> in a derived type is not
        /// used, while an override is, since the call is virtual.
        /// </summary>
        private static MethodInfo? GetShouldSerialize(PropertyInfo prop) =>
            prop.DeclaringType?.GetMethod($"ShouldSerialize{prop.Name}", Type.EmptyTypes) is { } method
            && method.ReturnType == typeof(bool)
                ? method
                : null;

        private static bool KeepsNullItemsThroughXml(
            PropertyInfo prop,
            Type itemType,
            XmlElementAttribute[] elementAttributes
        )
        {
            if (Nullable.GetUnderlyingType(itemType) is not null)
            {
                return true;
            }
            if (elementAttributes.Length > 0)
            {
                return elementAttributes.Any(a => a.IsNullable);
            }
            var arrayItemAttributes = prop.GetCustomAttributes<XmlArrayItemAttribute>().ToArray();
            return arrayItemAttributes.Length == 0 || arrayItemAttributes.Any(a => a.IsNullable);
        }

        /// <summary>
        /// The <see cref="DefaultValueAttribute"/> value, converted to the type of the property as XmlSerializer does
        /// </summary>
        private static object? GetDefaultValue(PropertyInfo prop)
        {
            if (prop.GetCustomAttribute<DefaultValueAttribute>() is not { Value: { } defaultValue })
            {
                return null;
            }
            if (Nullable.GetUnderlyingType(prop.PropertyType) is not null)
            {
                // XmlSerializer writes a nullable value type even when it equals the default
                return null;
            }

            var type = prop.PropertyType;
            if (defaultValue.GetType() == type)
            {
                return defaultValue;
            }
            try
            {
                return type.IsEnum
                    ? Enum.ToObject(type, defaultValue)
                    : Convert.ChangeType(defaultValue, type, CultureInfo.InvariantCulture);
            }
            catch (Exception e)
                when (e is InvalidCastException or FormatException or OverflowException or ArgumentException)
            {
                return null;
            }
        }

        /// <summary>
        /// Whether the model's own members leave the property out of the XML: <c>ShouldSerialize{Name}()</c> returns
        /// false or <c>{Name}Specified</c> is false
        /// </summary>
        public bool IsLeftOutByMember(object model) =>
            ShouldSerialize?.Invoke(model, null) is false
            || SpecifiedProperty?.GetValue(model) is false
            || SpecifiedField?.GetValue(model) is false;

        /// <summary>
        /// Whether XmlSerializer leaves the property out of the XML, so that reading it back never calls its setter
        /// </summary>
        public bool IsLeftOutOfXml(object model, object? value) =>
            IsLeftOutByMember(model)
            || (
                value is null ? !KeepsNull
                : IsFlatArray && value is Array { Length: 0 } ? true
                : DefaultValue is not null && Equals(value, DefaultValue)
            );
    }

    /// <summary>
    /// Initializes a null list, and gives a list left out of the XML the items a new object has in it, as reading the
    /// XML back would. The items of a stored list stay as they are, because they are what is written.
    /// </summary>
    private static void PrepareListForXmlStorage(
        object model,
        XmlPropertyMetadata prop,
        Func<object?> getNewInstance,
        int depth
    )
    {
        var list = (IList?)prop.Property.GetValue(model);
        if (list is not null)
        {
            foreach (var item in list)
            {
                if (item is not null)
                {
                    PrepareItem(item, depth - 1);
                }
            }
        }

        if (!prop.IsLeftOutByMember(model))
        {
            if (list is null)
            {
                if (prop.Property.CanWrite)
                {
                    // XmlSerializer never reads a list back as null
                    prop.Property.SetValue(model, Activator.CreateInstance(prop.Property.PropertyType));
                }
                return;
            }

            for (var i = list.Count - 1; i >= 0; i--)
            {
                switch (list[i])
                {
                    case null when !prop.KeepsNullItems:
                        list.RemoveAt(i);
                        break;
                    case string s:
                        var replaced = XmlInvalidCharsRegex().Replace(s, "\uFFFD");
                        if (replaced != s)
                        {
                            list[i] = replaced;
                        }
                        break;
                }
            }
            return;
        }

        var initialItems = getNewInstance() is { } newInstance ? (IList?)prop.Property.GetValue(newInstance) : null;
        if (list is null)
        {
            if (prop.Property.CanWrite)
            {
                prop.Property.SetValue(model, initialItems ?? Activator.CreateInstance(prop.Property.PropertyType));
            }
        }
        else if (
            initialItems is null ? list.Count > 0 : !list.Cast<object?>().SequenceEqual(initialItems.Cast<object?>())
        )
        {
            if (prop.Property.CanWrite)
            {
                // A new list, since another property, which is written, can hold the same one
                prop.Property.SetValue(model, initialItems ?? Activator.CreateInstance(prop.Property.PropertyType));
                return;
            }
            list.Clear();
            foreach (var item in initialItems ?? Array.Empty<object?>())
            {
                list.Add(item);
            }
        }
    }

    /// <summary>
    /// Prepares the items of a stored array as those of a list: it removes null items that are not written as
    /// <c>xsi:nil</c>, which needs a new array, and replaces characters XML can not hold in strings
    /// </summary>
    private static void PrepareArrayItems(object model, XmlPropertyMetadata prop, Array array, int depth)
    {
        var nullItems = 0;
        for (var i = 0; i < array.Length; i++)
        {
            switch (array.GetValue(i))
            {
                case null:
                    nullItems++;
                    break;
                case string s:
                    var replaced = XmlInvalidCharsRegex().Replace(s, "\uFFFD");
                    if (replaced != s)
                    {
                        array.SetValue(replaced, i);
                    }
                    break;
                case var item:
                    PrepareItem(item, depth - 1);
                    break;
            }
        }

        if (nullItems == 0 || prop.KeepsNullItems || !prop.Property.CanWrite)
        {
            return;
        }

        var items = Array.CreateInstance(
            array.GetType().GetElementType() ?? throw new UnreachableException("An array has an element type"),
            array.Length - nullItems
        );
        var index = 0;
        foreach (var item in array)
        {
            if (item is not null)
            {
                items.SetValue(item, index++);
            }
        }
        prop.Property.SetValue(model, items);
    }

    /// <summary>
    /// Prepares an item of a list or an array. An item that is itself a list or an array, as in <c>T[][]</c> or
    /// <c>List&lt;List&lt;T&gt;&gt;</c>, has its items prepared. Its null items are kept, since XmlSerializer writes
    /// them as <c>xsi:nil</c>.
    /// </summary>
    private static void PrepareItem(object item, int depth)
    {
        if (item is not IList nested || item is byte[])
        {
            PrepareModelForXmlStorage(item, depth);
            return;
        }
        if (depth < 0)
        {
            throw new Exception($"Recursion depth exceeded. {item.GetType().Name} is nested too deep.");
        }

        for (var i = 0; i < nested.Count; i++)
        {
            switch (nested[i])
            {
                case null:
                    break;
                case string s:
                    var replaced = XmlInvalidCharsRegex().Replace(s, "\uFFFD");
                    if (replaced != s)
                    {
                        nested[i] = replaced;
                    }
                    break;
                case var child:
                    PrepareItem(child, depth - 1);
                    break;
            }
        }
    }

    /// <summary>
    /// Gives a property that is left out of the XML the value it has in a new object, as reading the XML back would.
    /// </summary>
    /// <returns>Whether the property is left out of the XML</returns>
    private static bool ResetIfLeftOutOfXml(
        object model,
        XmlPropertyMetadata prop,
        object? value,
        Func<object?> getNewInstance
    )
    {
        if (!prop.Property.CanWrite || !prop.IsLeftOutOfXml(model, value))
        {
            return false;
        }

        if (prop.IsFlatArray)
        {
            // XmlSerializer collects the items of an array with [XmlElement] and always sets the property, to null
            // when there are none, whatever a new object has
            if (value is not null)
            {
                prop.Property.SetValue(model, null);
            }
            return true;
        }

        SetToNewObjectValue(model, prop.Property, getNewInstance);
        return true;
    }

    /// <summary>
    /// Sets the property to the value it has in a new object. It writes only when the value differs, so a setter with
    /// side effects does not run for a property that already has that value.
    /// </summary>
    private static void SetToNewObjectValue(object model, PropertyInfo prop, Func<object?> getNewInstance)
    {
        var newInstance = getNewInstance();
        var newValue =
            newInstance is not null ? prop.GetValue(newInstance)
            : prop.PropertyType.IsValueType && Nullable.GetUnderlyingType(prop.PropertyType) is null
                // default(T), without running a parameterless constructor that a struct can declare
                ? RuntimeHelpers.GetUninitializedObject(prop.PropertyType)
            : null;

        if (!Equals(prop.GetValue(model), newValue))
        {
            prop.SetValue(model, newValue);
        }
    }

    /// <summary>
    /// Creates an instance of the type with its public parameterless constructor, when it has one and no required
    /// members, the way a deserializer would create it.
    /// </summary>
    internal static bool TryCreateInstance(Type type, [NotNullWhen(true)] out object? instance)
    {
        var canBeCreated =
            !type.IsAbstract
            && type.GetConstructor(Type.EmptyTypes) is not null
            && !type.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute), inherit: true);
        instance = canBeCreated ? Activator.CreateInstance(type) : null;
        return instance is not null;
    }

    /// <summary>
    /// Set all <see cref="Guid"/> properties named "AltinnRowId" to Guid.Empty
    /// </summary>
    /// <returns>true if any changes to the data has been performed</returns>
    public static bool RemoveAltinnRowId(object model, int depth = 64)
    {
        var isModified = false;
        ArgumentNullException.ThrowIfNull(model);
        if (depth < 0)
        {
            throw new Exception(
                $"Recursion depth exceeded. {model.GetType().Name} in {model.GetType().Namespace} likely causes infinite recursion."
            );
        }
        var type = model.GetType();
        if (type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return isModified; // System.DateTime.Now causes infinite recursion, and we shuldn't recurse into system types anyway.
        }

        foreach (var prop in type.GetProperties())
        {
            // Handle guid fields named "AltinnRowId"
            if (PropertyIsAltinnRowGuid(prop))
            {
                isModified = true;
                prop.SetValue(model, Guid.Empty);
            }
            // Recurse into lists
            else if (prop.PropertyType.IsGenericType && prop.PropertyType.GetGenericTypeDefinition() == typeof(List<>))
            {
                var value = prop.GetValue(model);
                if (value is not null)
                {
                    foreach (var item in (IList)value)
                    {
                        // Recurse into values of a list
                        if (item is not null)
                        {
                            isModified |= RemoveAltinnRowId(item, depth - 1);
                        }
                    }
                }
            }
            // Recurse into all properties that are not lists
            else if (prop.GetIndexParameters().Length == 0)
            {
                var value = prop.GetValue(model);

                // continue recursion over all properties
                if (value is not null)
                {
                    isModified |= RemoveAltinnRowId(value, depth - 1);
                }
            }
        }

        return isModified;
    }

    private static bool PropertyIsAltinnRowGuid(PropertyInfo prop)
    {
        return prop.PropertyType == typeof(Guid) && prop.Name == "AltinnRowId";
    }

    /// <summary>
    /// Replace string values (including strings in lists) that match a key in <paramref name="replacements"/>
    /// </summary>
    /// <param name="model">The object to mutate</param>
    /// <param name="replacements">Map from the value to replace to its replacement</param>
    internal static void ReplaceStringValues(object model, IReadOnlyDictionary<string, string> replacements)
    {
        var type = model.GetType();
        if (type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return; // System.DateTime.Date causes infinite recursion, and we shouldn't recurse into system types anyway.
        }

        foreach (var prop in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (prop.GetIndexParameters().Length > 0)
            {
                continue; // Indexers can't be read without an index
            }

            var value = prop.GetValue(model);
            if (value is string s)
            {
                if (prop.SetMethod is not null && replacements.TryGetValue(s, out var replacement))
                {
                    prop.SetValue(model, replacement);
                }
            }
            else if (value is IList list)
            {
                ReplaceStringValuesInList(list, replacements);
            }
            else if (value is not null)
            {
                ReplaceStringValues(value, replacements);
            }
        }
    }

    private static void ReplaceStringValuesInList(IList list, IReadOnlyDictionary<string, string> replacements)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is string item && replacements.TryGetValue(item, out var replacement))
            {
                list[i] = replacement;
            }
            else if (list[i] is IList childList)
            {
                ReplaceStringValuesInList(childList, replacements);
            }
            else if (list[i] is { } child)
            {
                ReplaceStringValues(child, replacements);
            }
        }
    }
}
