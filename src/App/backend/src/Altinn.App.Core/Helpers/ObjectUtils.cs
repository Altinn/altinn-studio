using System.Collections;
using System.ComponentModel;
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
    /// * Ensure that all string properties with `[XmlTextAttribute]` that are empty or whitespace are set to null
    /// * Replace characters that XML can not hold in strings, also in `List&lt;string&gt;`, with U+FFFD
    /// * If a class has `[XmlTextAttribute]` and no value, set the parent property to null (if the other properties has [BindNever] attribute)
    /// * If a property is left out of the XML, set it to the value it has in a new object, because deserialization never
    ///   calls its setter. That is when its `ShouldSerialize{PropertyName}` method returns false, its `{PropertyName}Specified`
    ///   member is false, it equals its `[DefaultValue]`, or it is null and not written as `xsi:nil`, as nullable value
    ///   types and `[XmlElement(IsNullable = true)]` properties are
    /// * In a class with `[XmlIgnore]` properties, give them the value they have in a new object and then set each
    ///   property that is written again, in the order XmlSerializer reads them, because deserialization starts from a
    ///   new object and calls those setters. That is how `valueNullable` gets the value of `[XmlText] value`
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

        var methodInfos = type.GetMethods();
        object? newInstance = null;
        var newInstanceCreated = false;
        object? GetNewInstance()
        {
            if (!newInstanceCreated)
            {
                newInstanceCreated = true;
                TryCreateInstance(type, out newInstance);
            }
            return newInstance;
        }

        // Iterate over properties of the model
        foreach (var prop in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            // Property has a generic type that is a subtype of List<>
            if (prop.PropertyType.IsGenericType && prop.PropertyType.GetGenericTypeDefinition() == typeof(List<>))
            {
                PrepareListForXmlStorage(model, prop, methodInfos, GetNewInstance, depth);
            }
            else if (prop.GetIndexParameters().Length > 0)
            {
                // Ignore properties with index parameters
            }
            else
            {
                // Property does not have an index parameter, thus we should recurse into the property
                var value = prop.GetValue(model);
                if (value is null)
                {
                    ResetIfLeftOutOfXml(model, prop, methodInfos, GetNewInstance);
                    continue;
                }
                if (ResetIfLeftOutOfXml(model, prop, methodInfos, GetNewInstance))
                {
                    // Reading the XML back leaves the property as it is in a new object, so it needs no more steps
                    continue;
                }

                // Set string properties with [XmlText] attribute to null if they are empty or whitespace
                if (value is string s)
                {
                    if (string.IsNullOrWhiteSpace(s) && prop.GetCustomAttribute<XmlTextAttribute>() is not null)
                    {
                        // Ensure empty strings are set to null
                        prop.SetValue(model, null);
                    }
                    else
                    {
                        if (prop.SetMethod is not null)
                        {
                            // If a property doesn't have a setter, it hopefully doesn't have user input,
                            // and therefore it far less likely to have invalid XML chars. If that were the case
                            // we will still just error out when serializing to XML

                            // Remove invalid xml characters
                            prop.SetValue(model, XmlInvalidCharsRegex().Replace(s, "\uFFFD")); // \uFFFD is the unicode replacement character �
                        }
                    }
                }

                // continue recursion over all properties that are NOT null or value types
                PrepareModelForXmlStorage(value, depth - 1);

                // The steps above can set the property to null or make ShouldSerialize return false
                ResetIfLeftOutOfXml(model, prop, methodInfos, GetNewInstance);
            }
        }

        ReplayDeserializationSetters(model, type, methodInfos, GetNewInstance);
    }

    // Regex copied from: https://stackoverflow.com/a/961504
    // Which is based on spec: https://www.w3.org/TR/xml/#charsets
    [GeneratedRegex(
        @"(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]|[\uD800-\uDBFF](?![\uDC00-\uDFFF])|[\x00-\x08\x0B\x0C\x0E-\x1F\x7F-\x9F\uFEFF\uFFFE\uFFFF]"
    )]
    private static partial Regex XmlInvalidCharsRegex();

    /// <summary>
    /// Initializes a null list, and gives a list left out of the XML the items a new object has in it, as reading the
    /// XML back would. The items of a stored list stay as they are, because they are what is written.
    /// </summary>
    private static void PrepareListForXmlStorage(
        object model,
        PropertyInfo prop,
        MethodInfo[] methodInfos,
        Func<object?> getNewInstance,
        int depth
    )
    {
        var list = (IList?)prop.GetValue(model);
        if (list is not null)
        {
            foreach (var item in list)
            {
                if (item is not null)
                {
                    PrepareModelForXmlStorage(item, depth - 1);
                }
            }
        }

        if (!IsLeftOutByMember(model, prop, methodInfos))
        {
            if (list is null)
            {
                if (prop.CanWrite)
                {
                    // XmlSerializer never reads a list back as null
                    prop.SetValue(model, Activator.CreateInstance(prop.PropertyType));
                }
                return;
            }

            var keepsNullItems = KeepsNullItemsThroughXml(prop);
            for (var i = list.Count - 1; i >= 0; i--)
            {
                switch (list[i])
                {
                    case null when !keepsNullItems:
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

        var initialItems = getNewInstance() is { } newInstance ? (IList?)prop.GetValue(newInstance) : null;
        if (list is null)
        {
            if (prop.CanWrite)
            {
                prop.SetValue(model, initialItems ?? Activator.CreateInstance(prop.PropertyType));
            }
        }
        else if (
            initialItems is null ? list.Count > 0 : !list.Cast<object?>().SequenceEqual(initialItems.Cast<object?>())
        )
        {
            list.Clear();
            foreach (var item in initialItems ?? Array.Empty<object?>())
            {
                list.Add(item);
            }
        }
    }

    /// <summary>
    /// Whether the model's own members leave the property out of the XML: `ShouldSerialize{Name}()` returns false or
    /// the `{Name}Specified` property or field is false.
    /// </summary>
    private static bool IsLeftOutByMember(object model, PropertyInfo prop, MethodInfo[] methodInfos)
    {
        string methodName = $"ShouldSerialize{prop.Name}";

        var shouldSerializeMethod = methodInfos
            .Where(m => m.Name == methodName && m.GetParameters().Length == 0 && m.ReturnType == typeof(bool))
            .SingleElement();

        return shouldSerializeMethod?.Invoke(model, null) is false || GetSpecified(model, prop) is false;
    }

    /// <summary>
    /// The value of the public `{Name}Specified` bool property or field that XmlSerializer reads to decide whether to
    /// write the property, or null when there is none.
    /// </summary>
    private static bool? GetSpecified(object model, PropertyInfo prop)
    {
        var type = model.GetType();
        var name = $"{prop.Name}Specified";
        if (
            type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
                is { PropertyType: var propertyType, CanRead: true } specifiedProperty
            && propertyType == typeof(bool)
            && specifiedProperty.GetIndexParameters().Length == 0
        )
        {
            return (bool?)specifiedProperty.GetValue(model);
        }
        if (type.GetField(name, BindingFlags.Instance | BindingFlags.Public) is { FieldType: var fieldType } field)
        {
            return fieldType == typeof(bool) ? (bool?)field.GetValue(model) : null;
        }
        return null;
    }

    /// <summary>
    /// Sets the `{Name}Specified` member to true, as XmlSerializer does when it reads the property
    /// </summary>
    private static void SetSpecified(object model, PropertyInfo prop)
    {
        var type = model.GetType();
        var name = $"{prop.Name}Specified";
        if (type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public) is { } specifiedProperty)
        {
            if (
                specifiedProperty.PropertyType == typeof(bool)
                && specifiedProperty.CanWrite
                && specifiedProperty.GetIndexParameters().Length == 0
                && specifiedProperty.GetValue(model) is false
            )
            {
                specifiedProperty.SetValue(model, true);
            }
        }
        else if (
            type.GetField(name, BindingFlags.Instance | BindingFlags.Public) is { } field
            && field.FieldType == typeof(bool)
            && !field.IsInitOnly
        )
        {
            field.SetValue(model, true);
        }
    }

    /// <summary>
    /// Whether the value equals the property's <see cref="DefaultValueAttribute"/>, which XmlSerializer does not write
    /// </summary>
    private static bool EqualsDefaultValueAttribute(PropertyInfo prop, object? value)
    {
        if (value is null || prop.GetCustomAttribute<DefaultValueAttribute>() is not { Value: { } defaultValue })
        {
            return false;
        }

        var type = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
        if (defaultValue.GetType() != type)
        {
            try
            {
                // XmlSerializer converts the default value to the type of the property
                defaultValue = type.IsEnum
                    ? Enum.ToObject(type, defaultValue)
                    : Convert.ChangeType(defaultValue, type, CultureInfo.InvariantCulture);
            }
            catch (Exception e)
                when (e is InvalidCastException or FormatException or OverflowException or ArgumentException)
            {
                return false;
            }
        }
        return Equals(value, defaultValue);
    }

    /// <summary>
    /// Gives a property that is left out of the XML the value it has in a new object, as reading the XML back would.
    /// </summary>
    /// <returns>Whether the property is left out of the XML</returns>
    private static bool ResetIfLeftOutOfXml(
        object model,
        PropertyInfo prop,
        MethodInfo[] methodInfos,
        Func<object?> getNewInstance
    )
    {
        if (!prop.CanWrite || !IsLeftOutOfXml(model, prop, methodInfos))
        {
            return false;
        }

        SetToNewObjectValue(model, prop, getNewInstance);
        return true;
    }

    /// <summary>
    /// Whether XmlSerializer leaves the property out of the XML, so that reading it back never calls its setter
    /// </summary>
    private static bool IsLeftOutOfXml(object model, PropertyInfo prop, MethodInfo[] methodInfos)
    {
        if (IsLeftOutByMember(model, prop, methodInfos))
        {
            return true;
        }
        var value = prop.GetValue(model);
        return value is null ? !KeepsNullThroughXml(prop) : EqualsDefaultValueAttribute(prop, value);
    }

    /// <summary>
    /// Deserialization starts from a new object and calls the setter of each property it reads. When the class has
    /// <c>[XmlIgnore]</c> properties, which are not read, their value after reading the XML back is the value in a new
    /// object, changed by the setters of the properties that are read, such as <c>[XmlText] value</c> setting
    /// <c>valueNullable</c>. This gives them that value. Classes without <c>[XmlIgnore]</c> properties are left as
    /// they are, since setting the written values again would change nothing but run setters.
    /// </summary>
    private static void ReplayDeserializationSetters(
        object model,
        Type type,
        MethodInfo[] methodInfos,
        Func<object?> getNewInstance
    )
    {
        var properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
            .ToList();
        var ignored = properties.Where(p => p.IsDefined(typeof(XmlIgnoreAttribute))).ToList();
        if (ignored.Count == 0)
        {
            return;
        }

        // Read the written values before the [XmlIgnore] properties change, since getters can depend on them
        var written = properties
            .Where(p =>
                !p.IsDefined(typeof(XmlIgnoreAttribute))
                && !(p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(List<>))
                && !IsLeftOutOfXml(model, p, methodInfos)
            )
            .OrderBy(XmlReadOrder)
            .Select(p => (Property: p, Value: p.GetValue(model)))
            .ToList();

        foreach (var prop in ignored)
        {
            SetToNewObjectValue(model, prop, getNewInstance);
        }

        foreach (var (prop, value) in written)
        {
            prop.SetValue(model, value);
            SetSpecified(model, prop);
        }
    }

    /// <summary>
    /// The order XmlSerializer reads properties in: attributes first, then elements and text by their
    /// <c>Order</c>, or as declared, with the members of base classes first
    /// </summary>
    private static (int, int, int, int) XmlReadOrder(PropertyInfo prop)
    {
        var isAttribute = prop.IsDefined(typeof(XmlAttributeAttribute)) ? 0 : 1;
        var order = prop.GetCustomAttributes<XmlElementAttribute>().Select(a => a.Order).DefaultIfEmpty(-1).Max();
        var depth = 0;
        for (var t = prop.DeclaringType?.BaseType; t is not null; t = t.BaseType)
        {
            depth++;
        }
        return (isAttribute, order, depth, prop.MetadataToken);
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
    /// Whether XmlSerializer keeps a null value of the property through a round trip: it writes nullable value types
    /// and elements with <c>IsNullable = true</c> as <c>xsi:nil</c>. Properties with <c>[XmlIgnore]</c> are counted
    /// here too, since this method does not try to say what their value is after reading the XML back.
    /// </summary>
    private static bool KeepsNullThroughXml(PropertyInfo prop) =>
        Nullable.GetUnderlyingType(prop.PropertyType) is not null
        || prop.IsDefined(typeof(XmlIgnoreAttribute))
        || prop.GetCustomAttributes<XmlElementAttribute>().Any(a => a.IsNullable);

    /// <summary>
    /// Whether XmlSerializer writes a null item in the list as <c>xsi:nil</c>, so that it is read back. A list with
    /// <c>[XmlElement]</c> writes its items as elements of the parent, and leaves null items out unless
    /// <c>IsNullable = true</c>. Other lists write them as <c>xsi:nil</c> unless <c>[XmlArrayItem(IsNullable = false)]</c>.
    /// Items of nullable value types are always written as <c>xsi:nil</c>.
    /// </summary>
    private static bool KeepsNullItemsThroughXml(PropertyInfo prop)
    {
        var itemType = prop.PropertyType.GetGenericArguments()[0];
        if (Nullable.GetUnderlyingType(itemType) is not null)
        {
            return true;
        }
        var elementAttributes = prop.GetCustomAttributes<XmlElementAttribute>().ToList();
        if (elementAttributes.Count > 0)
        {
            return elementAttributes.Any(a => a.IsNullable);
        }
        var arrayItemAttributes = prop.GetCustomAttributes<XmlArrayItemAttribute>().ToList();
        return arrayItemAttributes.Count == 0 || arrayItemAttributes.Any(a => a.IsNullable);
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

    private static T? SingleElement<T>(this IEnumerable<T> source)
    {
        using var enumerator = source.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return default(T);
        }
        var result = enumerator.Current;
        return enumerator.MoveNext() ? default(T) : result;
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
