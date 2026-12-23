using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Helpers.DataModel;
using Altinn.App.Core.Internal.Expressions;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Data;

/// <summary>
/// Get data fields from a model, using string keys (like "Bedrifter[1].Ansatte[1].Alder")
/// </summary>
internal class ReflectionFormDataWrapper : IFormDataWrapper
{
    private object _dataModel;

    /// <summary>
    /// Constructor that wraps a POCO data model, and gives extra tools for working with the data in an object using json like keys and reflection
    /// </summary>
    public ReflectionFormDataWrapper(object dataModel, DataType dataType, DataElement? dataElement = null)
    {
        _dataModel = dataModel;
        DataType = dataType;
        DataElement = dataElement;
    }

    /// <inheritdoc />
    public Type BackingDataType => _dataModel.GetType();

    /// <inheritdoc />
    public DataType DataType { get; }

    /// <inheritdoc />
    public DataElement? DataElement { get; }

    /// <inheritdoc />
    public T BackingData<T>()
        where T : class
    {
        return (T)_dataModel;
    }

    /// <inheritdoc />
    public void ReplaceBackingData(object dataModel)
    {
        if (dataModel?.GetType() != _dataModel.GetType())
        {
            throw new ArgumentException(
                $"Data model must be of type {_dataModel.GetType().FullName}, (was {dataModel?.GetType().FullName ?? "null"})"
            );
        }
        _dataModel = dataModel;
    }

    /// <inheritdoc />
    public object? Get(ReadOnlySpan<char> path)
    {
        if (path.IsEmpty)
        {
            return null;
        }
        var field = path.ToString();
        if (string.IsNullOrEmpty(field))
        {
            throw new ArgumentException("Field cannot be empty");
        }
        return GetModelDataRecursive(field.Split('.'), 0, _dataModel);
    }

    /// <inheritdoc />
    public bool Set(ReadOnlySpan<char> path, ExpressionValue value)
    {
        if (path.IsEmpty)
        {
            return false;
        }
        var field = path.ToString();
        if (string.IsNullOrEmpty(field))
        {
            return false;
        }
        return SetModelData(field.Split('.'), _dataModel, value);
    }

    /// <inheritdoc />
    public bool AddRow(ReadOnlySpan<char> path, ExpressionValue value)
    {
        if (path.IsEmpty)
        {
            return false;
        }
        var keys = path.ToString().Split('.');
        var (key, groupIndex) = ParseKeyPart(keys[^1]);
        if (groupIndex is not null)
        {
            return false;
        }
        var container = GetOrCreateContainer(keys, _dataModel);
        if (container is null)
        {
            return false;
        }
        var prop = Array.Find(container.GetType().GetProperties(), p => IsPropertyWithJsonName(p, key));
        if (
            prop is null
            || !typeof(System.Collections.IList).IsAssignableFrom(prop.PropertyType)
            || prop.PropertyType == typeof(byte[])
        )
        {
            return false;
        }

        // Convert before the list is created, so a value that does not convert leaves the model unchanged
        var elementType = prop.PropertyType.IsSZArray
            ? prop.PropertyType.GetElementType()
            : prop.PropertyType.GetInterface("IList`1")?.GetGenericArguments().FirstOrDefault();
        if (elementType is null || !value.TryDeserialize(elementType, out var row))
        {
            return false;
        }

        if (prop.PropertyType.IsSZArray)
        {
            // An array cannot grow, so the property gets a new one with the row added
            var array = (Array?)prop.GetValue(container);
            var length = array?.Length ?? 0;
            var newArray = Array.CreateInstance(elementType, length + 1);
            array?.CopyTo(newArray, 0);
            newArray.SetValue(row, length);
            prop.SetValue(container, newArray);
            return true;
        }

        if (GetOrCreateList(container, prop) is not { } list)
        {
            return false;
        }
        list.Add(row);
        return true;
    }

    /// <inheritdoc />
    public void RemoveField(ReadOnlySpan<char> path)
    {
        RemoveField(path.ToString());
    }

    /// <inheritdoc />
    public ReadOnlySpan<char> AddIndexToPath(ReadOnlySpan<char> path, ReadOnlySpan<int> rowIndexes, Span<char> buffer)
    {
        string tmp = AddIndexes(path.ToString(), rowIndexes);
        if (tmp.Length > buffer.Length)
        {
            throw new ArgumentException("Buffer too small");
        }
        tmp.AsSpan().CopyTo(buffer);
        return buffer.Slice(0, tmp.Length);
    }

    /// <inheritdoc />
    public IFormDataWrapper Copy()
    {
        return new ReflectionFormDataWrapper(
            JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(_dataModel), _dataModel.GetType())
                ?? throw new InvalidOperationException("Failed to copy data model"),
            DataType,
            DataElement
        );
    }

    /// <inheritdoc />
    public void RemoveAltinnRowIds()
    {
        ObjectUtils.RemoveAltinnRowId(_dataModel);
    }

    /// <inheritdoc />
    public void InitializeAltinnRowIds()
    {
        ObjectUtils.InitializeAltinnRowId(_dataModel);
    }

    /// <inheritdoc />
    public void PrepareModelForXmlStorage()
    {
        ObjectUtils.PrepareModelForXmlStorage(_dataModel);
    }

    private static object? GetModelDataRecursive(string[] keys, int index, object currentModel)
    {
        if (index == keys.Length)
        {
            return currentModel;
        }

        var (key, groupIndex) = ParseKeyPart(keys[index]);
        var prop = Array.Find(currentModel.GetType().GetProperties(), p => IsPropertyWithJsonName(p, key));
        var childModel = prop?.GetValue(currentModel);
        if (childModel is null)
        {
            return null;
        }

        if (childModel is byte[])
        {
            // A byte[] is one value, so the path can neither index it nor continue into it
            return groupIndex is null && index == keys.Length - 1 ? childModel : null;
        }

        // Strings are enumerable in C#, and a byte[] is a value stored as one base64 string
        // Other enumerable types is treated as a collection
        if (!(childModel is not string and not byte[] && childModel is System.Collections.IEnumerable childModelList))
        {
            if (groupIndex is not null)
            {
                // Error, trying to index a non-collection
                return null;
            }
            return GetModelDataRecursive(keys, index + 1, childModel);
        }

        if (groupIndex is null)
        {
            if (index == keys.Length - 1)
            {
                // Return the full list if the last key is missing index
                return childModelList;
            }

            return null; // Error index for collection not specified
        }

        if (!TryGetElementAt(childModelList, groupIndex.Value, out var elementAt))
        {
            return null; // Error condition, no value at index
        }

        if (elementAt is null)
        {
            return null;
        }

        return GetModelDataRecursive(keys, index + 1, elementAt);
    }

    private static bool TryGetElementAt(System.Collections.IEnumerable enumerable, int index, out object? element)
    {
        // Return the element with index = groupIndex (could not find another way to get the n'th element in non-generic enumerable)
        foreach (var arrayElement in enumerable)
        {
            if (index-- < 1)
            {
                element = arrayElement;
                return true;
            }
        }

        element = null;
        return false;
    }

    private static readonly Regex _keyPartRegex = new(
        @"^([^\s\[\]\.]+)\[(\d*)\]?$",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(2)
    );

    private static (string key, int? index) ParseKeyPart(string keyPart)
    {
        if (keyPart.Length == 0)
        {
            return (keyPart, null);
        }
        if (keyPart[^1] != ']')
        {
            return (keyPart, null);
        }
        var match = _keyPartRegex.Match(keyPart);
        if (!match.Success)
        {
            throw new DataModelException($"Invalid key part {keyPart}");
        }

        var indexString = match.Groups[2].Value;

        if (indexString.Length == 0)
        {
            return (match.Groups[1].Value, null);
        }
        return (match.Groups[1].Value, int.Parse(indexString, CultureInfo.InvariantCulture));
    }

    private static bool SetModelData(string[] keys, object model, ExpressionValue value)
    {
        var container = GetOrCreateContainer(keys, model);
        if (container is null)
        {
            return false;
        }

        var (key, groupIndex) = ParseKeyPart(keys[^1]);
        var prop = Array.Find(container.GetType().GetProperties(), p => IsPropertyWithJsonName(p, key));
        if (prop is null)
        {
            return false;
        }

        if (groupIndex is null)
        {
            // A field that cannot hold null is set to the value it has in a new object, as RemoveField does
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined && IsNonNullableValueType(prop))
            {
                prop.SetValue(container, GetEmptyValue(container, prop));
                return true;
            }

            // Setting a simple property
            if (!value.TryDeserialize(prop.PropertyType, out var convertedValue))
            {
                return false;
            }
            if (
                convertedValue is null
                && prop.PropertyType.IsValueType
                && Nullable.GetUnderlyingType(prop.PropertyType) is null
            )
            {
                // Can't set a non-nullable value type to null
                return false;
            }
            try
            {
                prop.SetValue(container, convertedValue);
                return true;
            }
            catch (TargetException)
            {
                return false;
            }
        }

        // Setting an element in a list. A byte[] is a value, stored as one base64 string, like in the generated wrapper.
        if (prop.PropertyType == typeof(byte[]) || GetOrCreateList(container, prop) is not { } list)
        {
            return false;
        }

        if (groupIndex.Value < 0 || groupIndex.Value >= list.Count)
        {
            return false;
        }

        var listType = list.GetType();
        var elementType = listType.IsSZArray
            ? listType.GetElementType()
            : listType.GetGenericArguments().FirstOrDefault();
        if (elementType is null)
        {
            return false;
        }

        if (value.TryDeserialize(elementType, out var deserializedValue))
        {
            list[groupIndex.Value] = deserializedValue;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Get the list in the property, creating it when it is null (like the generated wrapper does).
    /// An array is not created, as an index is never in a new list.
    /// </summary>
    private static System.Collections.IList? GetOrCreateList(object model, PropertyInfo prop)
    {
        var list = prop.GetValue(model);
        if (
            list is null
            && !prop.PropertyType.IsArray
            && !prop.PropertyType.IsAbstract
            && typeof(System.Collections.IList).IsAssignableFrom(prop.PropertyType)
        )
        {
            list = Activator.CreateInstance(prop.PropertyType);
            prop.SetValue(model, list);
        }
        return list as System.Collections.IList;
    }

    /// <summary>
    /// Navigate to the object that has the last key as a property, creating objects on the way when they are null
    /// </summary>
    /// <returns>The object, or null if the path could not be resolved</returns>
    private static object? GetOrCreateContainer(string[] keys, object model)
    {
        var currentModel = model;
        for (var index = 0; index < keys.Length - 1; index++)
        {
            var (currentKey, currentGroupIndex) = ParseKeyPart(keys[index]);
            var currentProp = Array.Find(
                currentModel.GetType().GetProperties(),
                p => IsPropertyWithJsonName(p, currentKey)
            );
            if (currentProp is null)
            {
                return null;
            }

            var childModel = currentProp.GetValue(currentModel);
            if (childModel is null && currentProp.PropertyType.IsArray)
            {
                // An index is never in a new array, so there is nothing to create (like the generated wrapper)
                return null;
            }
            if (childModel is null)
            {
                // Create an instance of the property type if it's null
                childModel = Activator.CreateInstance(currentProp.PropertyType);
                if (childModel is null)
                {
                    return null;
                }
                currentProp.SetValue(currentModel, childModel);
            }

            if (childModel is byte[])
            {
                // A byte[] is one value, so the path cannot continue into it
                return null;
            }

            // Strings are enumerable in C#, and a byte[] is a value stored as one base64 string
            // Other enumerable types is treated as a collection
            if (
                !(
                    childModel is not string and not byte[]
                    && childModel is System.Collections.IEnumerable childModelList
                )
            )
            {
                if (currentGroupIndex is not null)
                {
                    // Error, trying to index a non-collection
                    return null;
                }
                currentModel = childModel;
                continue;
            }

            if (currentGroupIndex is null)
            {
                return null; // Error: index for collection not specified
            }

            if (!TryGetElementAt(childModelList, currentGroupIndex.Value, out var elementAt) || elementAt is null)
            {
                // No item at the index, or the list had a null item (we might consider creating a new instance)
                return null;
            }

            currentModel = elementAt;
        }

        return currentModel;
    }

    private static void AddIndexesRecursive(
        List<string> ret,
        Type currentModelType,
        ReadOnlySpan<string> keys,
        ReadOnlySpan<int> rowIndexes
    )
    {
        if (keys.Length == 0)
        {
            return;
        }
        if (IsValue(currentModelType))
        {
            // A value ends the path, as in the generated wrapper, so a segment after it is not in the model
            ret.Clear();
            return;
        }
        var (key, groupIndex) = ParseKeyPart(keys[0]);
        var prop = Array.Find(currentModelType.GetProperties(), p => IsPropertyWithJsonName(p, key));
        if (prop is null)
        {
            // Looking up something that does not exist is currently not an error, but should return null
            ret.Clear();
            return;
        }

        var childType = prop.PropertyType;

        // Everything that is an System.Collections.ICollection<> can be mapped to a repeating group
        // Other types are treated as a single value (no index[])
        // A byte[] is a value, stored as one base64 string
        var childTypeEnumerableParameter =
            childType == typeof(byte[]) ? null : childType.GetInterface("ICollection`1")?.GenericTypeArguments[0];
        if (childTypeEnumerableParameter is not null)
        {
            if (groupIndex is null)
            {
                if (rowIndexes.Length != 0)
                {
                    ret.Add($"{key}[{rowIndexes[0]}]");
                    rowIndexes = rowIndexes.Slice(1);
                }
                else
                {
                    if (keys.Length == 1)
                    {
                        ret.Add(key);
                        return;
                    }
                    // We don't have an index, but the path continues, so return empty to indicate failure
                    ret.Clear();
                    return;
                }
            }
            else
            {
                rowIndexes = default; //when you use a literal index, the context indexes are not to be used later.
                ret.Add($"{key}[{groupIndex}]");
            }

            AddIndexesRecursive(ret, childTypeEnumerableParameter, keys[1..], rowIndexes);
        }
        else
        {
            if (childType == typeof(byte[]))
            {
                // A byte[] is one value, so the path cannot index it
                if (groupIndex is not null)
                {
                    ret.Clear();
                    return;
                }
                ret.Add(key);
                AddIndexesRecursive(ret, childType, keys.Slice(1), rowIndexes);
                return;
            }
            if (groupIndex is not null)
            {
                throw new DataModelException("Index on non indexable property");
            }
            ret.Add(key);
            AddIndexesRecursive(ret, childType, keys.Slice(1), rowIndexes);
        }
    }

    /// <summary>
    /// A type the generated wrapper reads as one value: an enum, a byte[], or a type in the System namespace, such
    /// as string
    /// </summary>
    private static bool IsValue(Type type)
    {
        var underlyingType = Nullable.GetUnderlyingType(type) ?? type;
        return underlyingType.IsEnum || underlyingType == typeof(byte[]) || underlyingType.Namespace == "System";
    }

    /// <summary>
    /// Return a full dataModelBinding from a context aware binding by adding indexes
    /// </summary>
    /// <example>
    /// key = "bedrift.ansatte.navn"
    /// indexes = [1,2]
    /// => "bedrift[1].ansatte[2].navn"
    /// </example>
    private string AddIndexes(string field, ReadOnlySpan<int> rowIndexes = default)
    {
        var ret = new List<string>();
        AddIndexesRecursive(ret, _dataModel.GetType(), field.Split('.'), rowIndexes);
        return string.Join('.', ret);
    }

    private static bool IsPropertyWithJsonName(PropertyInfo propertyInfo, string key)
    {
        var ca = propertyInfo.CustomAttributes;

        // Read [JsonPropertyName("propName")] from System.Text.Json
        var system_text_json_attribute = (
            ca.FirstOrDefault(attr =>
                    attr.AttributeType == typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute)
                )
                ?.ConstructorArguments.FirstOrDefault()
                .Value as string
        );
        if (system_text_json_attribute is not null)
        {
            return system_text_json_attribute == key;
        }

        // Read [JsonProperty("propName")] from Newtonsoft.Json
        var newtonsoft_json_attribute = (
            ca.FirstOrDefault(attr => attr.AttributeType == typeof(Newtonsoft.Json.JsonPropertyAttribute))
                ?.ConstructorArguments.FirstOrDefault()
                .Value as string
        );
        // To remove dependency on Newtonsoft, while keeping compatibility
        // var newtonsoft_json_attribute = (ca.FirstOrDefault(attr => attr.AttributeType.FullName == "Newtonsoft.Json.JsonPropertyAttribute")?.ConstructorArguments.FirstOrDefault().Value as string);
        if (newtonsoft_json_attribute is not null)
        {
            return newtonsoft_json_attribute == key;
        }

        // Fallback to property name if all attributes could not be found
        var keyName = propertyInfo.Name;
        return keyName == key;
    }

    /// <summary>
    /// Set the value of a field in the model to default (null)
    /// </summary>
    private void RemoveField(string field)
    {
        var fieldSplit = field.Split('.');
        var keys = fieldSplit[0..^1];
        var (lastKey, lastGroupIndex) = ParseKeyPart(fieldSplit[^1]);

        var containingObject = GetModelDataRecursive(keys, 0, _dataModel);
        if (containingObject is null)
        {
            // Already empty field
            return;
        }

        if (containingObject is System.Collections.IEnumerable)
        {
            throw new NotImplementedException($"Tried to remove field {field}, ended in an enumerable");
        }

        var property = Array.Find(containingObject.GetType().GetProperties(), p => IsPropertyWithJsonName(p, lastKey));
        if (property is null)
        {
            return;
        }

        if (lastGroupIndex is not null)
        {
            // Remove row from list
            var propertyValue = property.GetValue(containingObject);
            if (propertyValue is null)
            {
                // Trying to remove row from a property that is already null
                return;
            }

            if (propertyValue is byte[])
            {
                // A byte[] is a value, stored as one base64 string, like in the generated wrapper
                return;
            }
            if (propertyValue is not System.Collections.IList listValue)
            {
                throw new ArgumentException(
                    $"Tried to remove row {field}, ended in a non-list ({propertyValue?.GetType()})"
                );
            }
            if (listValue.Count < lastGroupIndex)
            {
                throw new ArgumentException(
                    $"Tried to remove item at index {lastGroupIndex} but {field} only has {listValue.Count} elements"
                );
            }

            if (lastGroupIndex.Value < 0 || lastGroupIndex.Value >= listValue.Count)
            {
                // Index out of range, nothing to remove
                return;
            }
            if (listValue is Array array && array.GetType().IsSZArray)
            {
                // An array cannot shrink, so the property gets a new one without the row
                var newArray = Array.CreateInstance(
                    array.GetType().GetElementType() ?? typeof(object),
                    array.Length - 1
                );
                Array.Copy(array, newArray, lastGroupIndex.Value);
                Array.Copy(
                    array,
                    lastGroupIndex.Value + 1,
                    newArray,
                    lastGroupIndex.Value,
                    newArray.Length - lastGroupIndex.Value
                );
                property.SetValue(containingObject, newArray);
                return;
            }
            listValue.RemoveAt(lastGroupIndex.Value);
        }
        else
        {
            property.SetValue(containingObject, GetEmptyValue(containingObject, property));
        }
    }

    private static bool IsNonNullableValueType(PropertyInfo property) =>
        property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null;

    /// <summary>
    /// The value an empty property gets, such as when null is set or the property is removed. That is null, except
    /// for a value type that cannot hold null, which gets the value it has in a new object, as when JSON without the
    /// property is deserialized. The generated wrapper does the same.
    /// </summary>
    private static object? GetEmptyValue(object container, PropertyInfo property)
    {
        if (!IsNonNullableValueType(property))
        {
            return null;
        }

        var type = container.GetType();
        var canBeCreated =
            !type.IsAbstract
            && type.GetConstructor(Type.EmptyTypes) is not null
            && !type.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute), inherit: true);
        return canBeCreated
            ? property.GetValue(Activator.CreateInstance(type))
            : Activator.CreateInstance(property.PropertyType);
    }
}
