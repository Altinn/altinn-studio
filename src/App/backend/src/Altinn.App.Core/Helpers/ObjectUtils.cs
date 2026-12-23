using System.Collections;
using System.Diagnostics.CodeAnalysis;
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
    /// * Ensure that all string properties with `[XmlTextAttribute]` that are empty or whitespace are set to null
    /// * If a class has `[XmlTextAttribute]` and no value, set the parent property to null (if the other properties has [BindNever] attribute)
    /// * If a property is left out of the XML, set it to the value it has in a new object, because deserialization never
    ///   calls its setter. That is when its `ShouldSerialize{PropertyName}` method returns false, or when it is null and
    ///   not written as `xsi:nil`, as nullable value types and `[XmlElement(IsNullable = true)]` properties are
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

        if (!ShouldSerializeReturnsFalse(model, prop, methodInfos))
        {
            if (list is null && prop.CanWrite)
            {
                // XmlSerializer never reads a list back as null
                prop.SetValue(model, Activator.CreateInstance(prop.PropertyType));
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

    private static bool ShouldSerializeReturnsFalse(object model, PropertyInfo prop, MethodInfo[] methodInfos)
    {
        string methodName = $"ShouldSerialize{prop.Name}";

        var shouldSerializeMethod = methodInfos
            .Where(m => m.Name == methodName && m.GetParameters().Length == 0 && m.ReturnType == typeof(bool))
            .SingleElement();

        return shouldSerializeMethod?.Invoke(model, null) is false;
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
        var leftOut =
            ShouldSerializeReturnsFalse(model, prop, methodInfos)
            || (prop.GetValue(model) is null && !KeepsNullThroughXml(prop));
        if (!prop.CanWrite || !leftOut)
        {
            return false;
        }

        SetToNewObjectValue(model, prop, getNewInstance);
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
    /// Whether XmlSerializer keeps a null value of the property through a round trip: it writes nullable value types
    /// and elements with <c>IsNullable = true</c> as <c>xsi:nil</c>. Properties with <c>[XmlIgnore]</c> are counted
    /// here too, since this method does not try to say what their value is after reading the XML back.
    /// </summary>
    private static bool KeepsNullThroughXml(PropertyInfo prop) =>
        Nullable.GetUnderlyingType(prop.PropertyType) is not null
        || prop.IsDefined(typeof(XmlIgnoreAttribute))
        || prop.GetCustomAttributes<XmlElementAttribute>().Any(a => a.IsNullable);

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
