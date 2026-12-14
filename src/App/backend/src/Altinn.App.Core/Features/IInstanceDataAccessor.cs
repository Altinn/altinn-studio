using Altinn.App.Core.Extensions;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features;

/// <summary>
/// Service for accessing data from other data elements in the
/// </summary>
public interface IInstanceDataAccessor
{
    /// <summary>
    /// The instance that the accessor can access data for.
    /// </summary>
    Instance Instance { get; }

    /// <summary>
    /// If available, the language currently preferred for the user.
    /// </summary>
    string? Language { get; }

    /// <summary>
    /// If available, the taskId context for which data is being accessed.
    /// </summary>
    string? TaskId { get; }

    /// <summary>
    /// Get the data types from application metadata.
    /// </summary>
    IReadOnlyCollection<DataType> DataTypes { get; }

    /// <summary>
    /// Get the actual data represented in the data element.
    /// </summary>
    /// <returns>The deserialized data model for this data element</returns>
    /// <exception cref="InvalidOperationException">when identifier does not exist in instance.Data with an applogic data type</exception>
    Task<object> GetFormData(DataElementIdentifier dataElementIdentifier);

    /// <summary>
    /// Get the actual data represented in the data element wrapped in an <see cref="IFormDataWrapper"/>.
    /// </summary>
    /// <remarks>
    /// On an <see cref="IInstanceDataMutator"/>, <see cref="IFormDataWrapper.ReplaceBackingData"/> replaces the form data of the element.
    /// </remarks>
    /// <returns>The wrapper around the deserialized data model for this data element</returns>
    /// <exception cref="InvalidOperationException">when identifier does not exist in instance.Data with an applogic data type</exception>
    Task<IFormDataWrapper> GetFormDataWrapper(DataElementIdentifier dataElementIdentifier);

    /// <summary>
    /// Every UI folder of the app, with the folder of the task the accessor reads the data of as the default, or null
    /// when there is no task or the accessor doesn't know the layouts.
    /// </summary>
    /// <remarks>
    /// Internal until there is an abstraction for the components of a task and its subforms that is fit to be public.
    /// </remarks>
    internal LayoutModel? Layout => null;

    /// <summary>
    /// Translate a text key of the app to <see cref="Language"/>, with the text's variables read from the data of this
    /// accessor.
    /// </summary>
    /// <param name="key">The text key</param>
    /// <param name="context">The component, and its row, that the variables in repeating groups are read in</param>
    /// <param name="customTextParameters">Values for the text's parameters</param>
    /// <returns>The text, or null when the app has no text with the key</returns>
    Task<string?> TranslateTextKey(
        string key,
        ComponentContext? context = null,
        Dictionary<string, string>? customTextParameters = null
    );

    /// <summary>
    /// Get a <see cref="ICleanInstanceDataAccessor"/> that provides access to the cleaned data (where all fields marked as "hidden" are removed).
    /// </summary>
    /// <remarks>
    /// Rows hidden with "hiddenRow" on group components are deleted, so the rows after them get a lower index.
    /// <see cref="CleanInstanceDataAccessorExtensions.ToOriginalField"/> finds the same field in the original data.
    /// </remarks>
    ICleanInstanceDataAccessor GetCleanAccessor();

    /// <summary>
    /// Get a <see cref="IInstanceDataAccessor"/> that provides access to the
    /// storage persisted before any in-memory changes in this request.
    /// </summary>
    /// <remarks>
    /// Unchanged data elements are loaded lazily. For a binary data element updated through the unit of work, the
    /// previous bytes are available only when the element was read before its first update. Otherwise,
    /// <see cref="GetBinaryData"/> on the returned accessor throws <see cref="InvalidOperationException"/>.
    /// </remarks>
    internal IInstanceDataAccessor GetPreviousDataAccessor();

    /// <summary>
    /// Gets the raw binary data from a DataElement.
    /// </summary>
    /// <remarks>Form data elements (with appLogic) will get json serialized UTF-8</remarks>
    /// <exception cref="InvalidOperationException">when identifier does not exist in instance.Data</exception>
    Task<ReadOnlyMemory<byte>> GetBinaryData(DataElementIdentifier dataElementIdentifier);

    /// <summary>
    /// Get a data element from an instance by id,
    /// </summary>
    /// <exception cref="InvalidOperationException">If the data element is not found on the instance</exception>
    DataElement GetDataElement(DataElementIdentifier dataElementIdentifier);

    /// <summary>
    /// Currently marked internal, as we might want to deprecate <see cref="LayoutEvaluatorState"/> and use
    /// <see cref="IInstanceDataAccessor"/> directly in the expression evaluator.
    /// </summary>
    /// <returns></returns>
    internal LayoutEvaluatorState GetLayoutEvaluatorState();

    /// <summary>
    /// <para>Set the authentication method used when reading and writing data of the given data type.</para>
    /// <para>This method allows multiple calls to the same <see cref="DataType"/> key, but only the last
    /// invocation will be used by the read/write process. If you need to obtain a list of currently registered
    /// overrides, see the <see cref="AuthenticationMethodOverrides"/> property.</para>
    /// </summary>
    /// <param name="dataType">The <see cref="DataType"/> this configuration applies to.</param>
    /// <param name="method">The <see cref="StorageAuthenticationMethod"/> to associate with the given data type.</param>
    void OverrideAuthenticationMethod(DataType dataType, StorageAuthenticationMethod method);

    /// <summary>
    /// Gets the currently registered authentication method overrides.
    /// </summary>
    IReadOnlyDictionary<DataType, StorageAuthenticationMethod> AuthenticationMethodOverrides { get; }
}

/// <summary>
/// Extension methods for IInstanceDataAccessor to simplify usage.
/// </summary>
public static class IInstanceDataAccessorExtensions
{
    /// <summary>
    /// Get the data type from application with the given type.
    /// </summary>
    /// <returns>The data type (or null if it does not exist)</returns>
    public static DataType GetDataType(this IInstanceDataAccessor dataAccessor, string dataTypeId)
    {
        return dataAccessor.DataTypes.FirstOrDefault(dataType =>
                dataTypeId.Equals(dataType.Id, StringComparison.Ordinal)
            )
            ?? throw new InvalidOperationException(
                $"Data type {dataTypeId} not found in applicationmetadata.json (found: {string.Join(", ", dataAccessor.DataTypes.Select(d => d.Id))})"
            );
    }

    /// <summary>
    /// Get the dataType of a data element.
    /// </summary>
    /// <throws>Throws an InvalidOperationException if the data element is not found on the instance</throws>
    public static DataType GetDataType(
        this IInstanceDataAccessor dataAccessor,
        DataElementIdentifier dataElementIdentifier
    )
    {
        var dataType = dataElementIdentifier.DataTypeId ?? dataAccessor.GetDataElement(dataElementIdentifier).DataType;
        return dataAccessor.GetDataType(dataType);
    }

    /// <summary>
    /// Get the data type from a C# class reference.
    ///
    /// Note that this throws an error if multiple data types have a ClassRef that matches the given type.
    /// </summary>
    /// <exception cref="InvalidOperationException">If multiple dataType have a ClassRef that matches the given type</exception>
    public static DataType GetDataType<T>(this IInstanceDataAccessor accessor)
    {
        var dataTypes = accessor.DataTypes.Where(d => d.AppLogic?.ClassRef == typeof(T).FullName).ToArray();
        if (dataTypes.Length == 1)
        {
            return dataTypes[0];
        }

        if (dataTypes.Length == 0)
        {
            throw new InvalidOperationException(
                $"Data type for {typeof(T).FullName} not found in applicationmetadata.json"
            );
        }

        throw new InvalidOperationException(
            $"Multiple data types found that references {typeof(T).FullName} found for multiple in applicationmetadata.json ({string.Join(", ", dataTypes.Select(d => d.Id))}). This means you can't access data just based on type parameter<T>."
        );
    }

    /// <summary>
    /// Get the actual data represented in the data element (cast into T).
    /// </summary>
    /// <returns>The deserialized data model for this data element or an exception for non-form data elements</returns>
    public static async Task<T> GetFormData<T>(
        this IInstanceDataAccessor accessor,
        DataElementIdentifier dataElementIdentifier
    )
        where T : class
    {
        IFormDataWrapper data = await accessor.GetFormDataWrapper(dataElementIdentifier);
        return data.BackingData<T>();
    }

    /// <summary>
    /// Extension method to get formdata from a type parameter that must match dataType.AppLogic.ClassRef.
    /// </summary>
    /// <remarks>
    /// This method only supports data types with MaxCount = 1.
    /// </remarks>
    public static async Task<T?> GetFormData<T>(this IInstanceDataAccessor accessor)
        where T : class
    {
        var dataType = accessor.GetDataType<T>();
        return await accessor.GetFormData<T>(dataType);
    }

    /// <summary>
    /// Get form data from a specific data type. (The data type must have MaxCount = 1)
    /// </summary>
    public static async Task<T?> GetFormData<T>(this IInstanceDataAccessor accessor, DataType dataType)
        where T : class
    {
        if (dataType.MaxCount != 1)
        {
            throw new InvalidOperationException(
                $"Data type {dataType.Id} is not a single instance data type, but has MaxCount = {dataType.MaxCount}"
            );
        }

        var dataTypeId = dataType.Id;

        var dataElement = accessor.Instance.Data.FirstOrDefault(dataElement =>
            dataTypeId.Equals(dataElement.DataType, StringComparison.Ordinal)
        );
        if (dataElement is null)
        {
            return null;
        }

        return await accessor.GetFormData<T>(dataElement);
    }

    /// <summary>
    /// Retrieves the form data wrapper based on the provided model binding and default data element identifier.
    /// </summary>
    /// <param name="dataAccessor">The instance data accessor used to fetch data elements and types.</param>
    /// <param name="modelBinding">The model binding containing metadata, such as the data type to retrieve.</param>
    /// <param name="defaultDataElementIdentifier">The identifier for the default data element to use if no specific type is defined in the model binding.</param>
    /// <returns>The form data wrapper object if a data element of the specified type exists; otherwise, null.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the model binding specifies a data type with a MaxCount greater than 1,
    /// as only data types with MaxCount equal to 1 can be used in data bindings outside subforms.
    /// </exception>
    public static async Task<IFormDataWrapper?> GetFormDataWrapper(
        this IInstanceDataAccessor dataAccessor,
        ModelBinding modelBinding,
        DataElementIdentifier? defaultDataElementIdentifier
    )
    {
        // Return default when data binding does not specify type
        if (modelBinding.DataType is null)
        {
            if (!defaultDataElementIdentifier.HasValue)
            {
                throw new InvalidOperationException(
                    $"DataModelBindings must either have DataType, or be in a context with a defaultDataElementIdentifier"
                );
            }
            return await dataAccessor.GetFormDataWrapper(defaultDataElementIdentifier.Value);
        }

        // Return default when the specified type matches the default data element type
        if (defaultDataElementIdentifier.HasValue)
        {
            var defaultDataElement = dataAccessor.GetDataElement(defaultDataElementIdentifier.Value);

            if (defaultDataElement.DataType == modelBinding.DataType)
            {
                return await dataAccessor.GetFormDataWrapper(defaultDataElementIdentifier.Value);
            }
        }

        // Verify MaxCount == 1 for referenced types
        var dataType = dataAccessor.GetDataType(modelBinding.DataType);
        if (dataType.MaxCount == 1)
        {
            if (dataAccessor.GetDataElementsForType(dataType).FirstOrDefault() is { } dataElement)
            {
                return await dataAccessor.GetFormDataWrapper(dataElement);
            }

            return null;
        }

        // Raise the correct error
        if (dataType.AppLogic?.ClassRef is null)
        {
            throw new InvalidOperationException(
                $"{dataType.Id} has no classRef in applicationmetadata.json and can't be used as a data model in layouts"
            );
        }
        if (dataType.MaxCount != 1)
        {
            throw new InvalidOperationException(
                $"{dataType.Id} has maxCount different from 1 in applicationmetadata.json and must be part of a subform when used in layouts"
            );
        }
        throw new InvalidOperationException($"Data element with type {dataType.Id} not found on instance");
    }

    /// <summary>
    /// Get an array of all the form data elements that has the given type as AppLogic.ClassRef.
    /// </summary>
    public static async Task<T[]> GetAllFormData<T>(this IInstanceDataAccessor accessor)
        where T : class
    {
        var dataType = accessor.GetDataType<T>();
        return await accessor.GetAllFormData<T>(dataType);
    }

    /// <summary>
    /// Get an array of all the form data elements that has the given DataType
    /// </summary>
    public static async Task<T[]> GetAllFormData<T>(this IInstanceDataAccessor accessor, DataType dataType)
        where T : class
    {
        return await Task.WhenAll(accessor.GetDataElementsForType(dataType).Select(e => accessor.GetFormData<T>(e)));
    }

    /// <summary>
    /// Get all elements of a specific data type.
    /// </summary>
    public static IEnumerable<DataElement> GetDataElementsForType(
        this IInstanceDataAccessor accessor,
        string dataTypeId
    ) => accessor.Instance.Data.Where(dataElement => dataTypeId.Equals(dataElement.DataType, StringComparison.Ordinal));

    /// <summary>
    /// Get all elements of a specific data type.
    /// </summary>
    public static IEnumerable<DataElement> GetDataElementsForType(
        this IInstanceDataAccessor accessor,
        DataType dataType
    ) => accessor.GetDataElementsForType(dataType.Id);

    /// <summary>
    /// Retrieves the data elements associated with a specific task.
    /// </summary>
    /// <returns>An enumerable collection of tuples containing the data type and data element associated with the specified task.</returns>
    public static IEnumerable<(DataType dataType, DataElement dataElement)> GetDataElementsForTask(
        this IInstanceDataAccessor accessor,
        string taskId
    )
    {
        foreach (var dataElement in accessor.Instance.Data)
        {
            var dataType = accessor.GetDataType(dataElement.DataType);
            if (dataType?.IsBoundToTask(taskId) is true)
            {
                yield return (dataType, dataElement);
            }
        }
    }

    /// <summary>
    /// Get all form data elements along with their data types.
    /// </summary>
    public static IEnumerable<(DataType dataType, DataElement dataElement)> GetDataElementsWithFormData(
        this IInstanceDataAccessor accessor
    )
    {
        foreach (var dataElement in accessor.Instance.Data)
        {
            var dataType = accessor.GetDataType(dataElement.DataType);
            if (dataType?.AppLogic?.ClassRef is not null)
            {
                yield return (dataType, dataElement);
            }
        }
    }

    /// <summary>
    /// Get all form data elements along with their data types for a specific task.
    /// </summary>
    public static IEnumerable<(DataType dataType, DataElement dataElement)> GetDataElementsWithFormDataForTask(
        this IInstanceDataAccessor accessor,
        string taskId
    )
    {
        foreach (var dataElement in accessor.Instance.Data)
        {
            var dataType = accessor.GetDataType(dataElement.DataType);
            if (dataType?.AppLogic?.ClassRef is not null && dataType.IsBoundToTask(taskId))
            {
                yield return (dataType, dataElement);
            }
        }
    }

    /// <summary>
    /// Get all data elements along with their data types.
    /// </summary>
    public static IEnumerable<(DataType dataType, DataElement dataElement)> GetDataElements(
        this IInstanceDataAccessor accessor
    )
    {
        foreach (var dataElement in accessor.Instance.Data)
        {
            var dataType = accessor.GetDataType(dataElement.DataType);
            yield return (dataType, dataElement);
        }
    }
}
