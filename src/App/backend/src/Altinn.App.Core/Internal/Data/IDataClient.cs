using Altinn.App.Core.Features;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Data;

// [Obsolete] TODO: Remove default implementations without authentication method and cancellation token when breaking binary compatibility in the next major version.

/// <summary>
/// Interface for data handling
/// </summary>
public interface IDataClient
{
    /// <summary>
    /// Creates a new data element for the given instance and data model
    /// </summary>
    /// <param name="instance">The instance to add the element to</param>
    /// <param name="dataTypeId">The id of the data type to add</param>
    /// <param name="dataToSerialize">An instance of the class for the form data</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    /// <returns></returns>
    Task<DataElement> InsertFormData(
        Instance instance,
        string dataTypeId,
        object dataToSerialize,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Creates a new data element for the given instance and data model
    /// </summary>
    /// <param name="instance">The instance to add the element to</param>
    /// <param name="dataTypeId">The id of the data type to add</param>
    /// <param name="dataToSerialize">An instance of the class for the form data</param>
    /// <returns></returns>
    Task<DataElement> InsertFormData(Instance instance, string dataTypeId, object dataToSerialize) =>
        InsertFormData(instance, dataTypeId, dataToSerialize, null, default);

    /// <summary>
    /// updates the form data
    /// </summary>
    /// <param name="instance">The instance</param>
    /// <param name="dataToSerialize">The form data to serialize</param>
    /// <param name="dataElement">The data element</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    Task<DataElement> UpdateFormData(
        Instance instance,
        object dataToSerialize,
        DataElement dataElement,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// updates the form data
    /// </summary>
    /// <param name="instance">The instance</param>
    /// <param name="dataToSerialize">The form data to serialize</param>
    /// <param name="dataElement">The data element</param>
    Task<DataElement> UpdateFormData(Instance instance, object dataToSerialize, DataElement dataElement) =>
        UpdateFormData(instance, dataToSerialize, dataElement, null, default);

    /// <summary>
    /// Gets the deserialized form data
    /// </summary>
    /// <param name="instance">The instance</param>
    /// <param name="dataElement">The data element</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    /// <returns></returns>
    Task<object> GetFormData(
        Instance instance,
        DataElement dataElement,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the deserialized form data
    /// </summary>
    /// <param name="instance">The instance</param>
    /// <param name="dataElement">The data element</param>
    /// <returns></returns>
    Task<object> GetFormData(Instance instance, DataElement dataElement) =>
        GetFormData(instance, dataElement, null, default);

    /// <summary>
    /// Gets the data as is.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="dataId">the data id</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    /// <returns>
    /// A stream over the data. The caller owns the stream and should dispose it: it holds the underlying
    /// HTTP response, which is released with it.
    /// </returns>
    /// <exception cref="Altinn.App.Core.Helpers.PlatformHttpException">Thrown when the data element is not found or other HTTP errors occur</exception>
    Task<Stream> GetBinaryData(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the data as is.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="dataId">the data id</param>
    /// <returns>
    /// A stream over the data. The caller owns the stream and should dispose it: it holds the underlying
    /// HTTP response, which is released with it.
    /// </returns>
    /// <exception cref="Altinn.App.Core.Helpers.PlatformHttpException">Thrown when the data element is not found or other HTTP errors occur</exception>
    Task<Stream> GetBinaryData(int instanceOwnerPartyId, Guid instanceGuid, Guid dataId) =>
        GetBinaryData(instanceOwnerPartyId, instanceGuid, dataId, null, default);

    /// <summary>
    /// Gets the data as an unbuffered stream for memory-efficient processing of large files.
    /// Throws <see cref="Altinn.App.Core.Helpers.PlatformHttpException"/> if the data element is not found or other HTTP errors occur.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="dataId">the data id</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="timeout">Optional timeout for the operation. Defaults to 100 seconds if not specified.</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    /// <returns>
    /// An unbuffered stream over the data. The caller owns the stream and must dispose it: it holds the
    /// underlying HTTP response — and with it a connection — open until it is disposed.
    /// </returns>
    /// <exception cref="Altinn.App.Core.Helpers.PlatformHttpException">Thrown when the data element is not found or other HTTP errors occur</exception>
    Task<Stream> GetBinaryDataStream(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the data as an unbuffered stream for memory-efficient processing of large files.
    /// Throws <see cref="Altinn.App.Core.Helpers.PlatformHttpException"/> if the data element is not found or other HTTP errors occur.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="dataId">the data id</param>
    /// <returns>
    /// An unbuffered stream over the data. The caller owns the stream and must dispose it: it holds the
    /// underlying HTTP response — and with it a connection — open until it is disposed.
    /// </returns>
    /// <exception cref="Altinn.App.Core.Helpers.PlatformHttpException">Thrown when the data element is not found or other HTTP errors occur</exception>
    Task<Stream> GetBinaryDataStream(int instanceOwnerPartyId, Guid instanceGuid, Guid dataId) =>
        GetBinaryDataStream(instanceOwnerPartyId, instanceGuid, dataId, null, null, default);

    /// <summary>
    /// Similar to GetBinaryData, but returns the raw bytes instead of a cached stream
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="dataId">the data id</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    /// <returns>The raw bytes from storage</returns>
    Task<byte[]> GetDataBytes(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Similar to GetBinaryData, but returns the raw bytes instead of a cached stream
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="dataId">the data id</param>
    /// <returns>The raw bytes from storage</returns>
    Task<byte[]> GetDataBytes(int instanceOwnerPartyId, Guid instanceGuid, Guid dataId) =>
        GetDataBytes(instanceOwnerPartyId, instanceGuid, dataId, null, default);

    /// <summary>
    /// Method that gets metadata on form attachments ordered by attachmentType
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    /// <returns>A list with attachments metadata ordered by attachmentType</returns>
    Task<List<AttachmentList>> GetBinaryDataList(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Method that gets metadata on form attachments ordered by attachmentType
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <returns>A list with attachments metadata ordered by attachmentType</returns>
    Task<List<AttachmentList>> GetBinaryDataList(int instanceOwnerPartyId, Guid instanceGuid) =>
        GetBinaryDataList(instanceOwnerPartyId, instanceGuid, null, default);

    /// <summary>
    /// Method that removes a data element from disk/storage immediately or marks it as deleted.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="dataGuid">The attachment id</param>
    /// <param name="delay">A boolean indicating whether or not the delete should be executed immediately or delayed</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    Task<bool> DeleteData(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid dataGuid,
        bool delay,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Method that removes a data element from disk/storage immediately or marks it as deleted.
    /// </summary>
    /// <param name="instanceOwnerPartyId">The instance owner id</param>
    /// <param name="instanceGuid">The instance id</param>
    /// <param name="dataGuid">The attachment id</param>
    /// <param name="delay">A boolean indicating whether or not the delete should be executed immediately or delayed</param>
    Task<bool> DeleteData(int instanceOwnerPartyId, Guid instanceGuid, Guid dataGuid, bool delay) =>
        DeleteData(instanceOwnerPartyId, instanceGuid, dataGuid, delay, null, default);

    /// <summary>
    /// Method that updates a form attachments to disk/storage and returns the updated data element.
    /// </summary>
    /// <param name="instanceIdentifier">Instance identifier instanceOwnerPartyId and instanceGuid</param>
    /// <param name="contentType">Content type of the updated binary data</param>
    /// <param name="filename">Filename of the updated binary data</param>
    /// <param name="dataGuid">Guid of the data element to update</param>
    /// <param name="stream">Updated binary data</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    Task<DataElement> UpdateBinaryData(
        InstanceIdentifier instanceIdentifier,
        string? contentType,
        string? filename,
        Guid dataGuid,
        Stream stream,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Method that updates a form attachments to disk/storage and returns the updated data element.
    /// </summary>
    /// <param name="instanceIdentifier">Instance identifier instanceOwnerPartyId and instanceGuid</param>
    /// <param name="contentType">Content type of the updated binary data</param>
    /// <param name="filename">Filename of the updated binary data</param>
    /// <param name="dataGuid">Guid of the data element to update</param>
    /// <param name="stream">Updated binary data</param>
    Task<DataElement> UpdateBinaryData(
        InstanceIdentifier instanceIdentifier,
        string? contentType,
        string? filename,
        Guid dataGuid,
        Stream stream
    ) => UpdateBinaryData(instanceIdentifier, contentType, filename, dataGuid, stream, null, default);

    /// <summary>
    /// Insert a binary data element.
    /// </summary>
    /// <param name="instanceId">instanceId = {instanceOwnerPartyId}/{instanceGuid}</param>
    /// <param name="dataType">data type</param>
    /// <param name="contentType">content type</param>
    /// <param name="filename">filename</param>
    /// <param name="stream">the stream to stream</param>
    /// <param name="generatedFromTask">Optional field to set what task the binary data was generated from</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    Task<DataElement> InsertBinaryData(
        string instanceId,
        string dataType,
        string contentType,
        string? filename,
        Stream stream,
        string? generatedFromTask = null,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Insert a binary data element.
    /// </summary>
    /// <param name="instanceId">instanceId = {instanceOwnerPartyId}/{instanceGuid}</param>
    /// <param name="dataType">data type</param>
    /// <param name="contentType">content type</param>
    /// <param name="filename">filename</param>
    /// <param name="stream">the stream to stream</param>
    /// <param name="generatedFromTask">Optional field to set what task the binary data was generated from</param>
    Task<DataElement> InsertBinaryData(
        string instanceId,
        string dataType,
        string contentType,
        string? filename,
        Stream stream,
        string? generatedFromTask
    ) => InsertBinaryData(instanceId, dataType, contentType, filename, stream, generatedFromTask, null, default);

    /// <summary>
    /// Insert a binary data element.
    /// </summary>
    /// <param name="instanceId">instanceId = {instanceOwnerPartyId}/{instanceGuid}</param>
    /// <param name="dataType">data type</param>
    /// <param name="contentType">content type</param>
    /// <param name="filename">filename</param>
    /// <param name="stream">the stream to stream</param>
    Task<DataElement> InsertBinaryData(
        string instanceId,
        string dataType,
        string contentType,
        string? filename,
        Stream stream
    ) => InsertBinaryData(instanceId, dataType, contentType, filename, stream, null, null, default);

    /// <summary>
    /// Updates the data element metadata object.
    /// </summary>
    /// <param name="instance">The instance which is not updated</param>
    /// <param name="dataElement">The data element with values to update</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    /// <returns>the updated data element</returns>
    Task<DataElement> Update(
        Instance instance,
        DataElement dataElement,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Updates the data element metadata object.
    /// </summary>
    /// <param name="instance">The instance which is not updated</param>
    /// <param name="dataElement">The data element with values to update</param>
    /// <returns>the updated data element</returns>
    Task<DataElement> Update(Instance instance, DataElement dataElement) =>
        Update(instance, dataElement, null, default);

    /// <summary>
    /// Lock data element in storage
    /// </summary>
    /// <remarks>Storage ignores the lock on data of a type that has <c>taskIds</c>.</remarks>
    /// <param name="instanceIdentifier">InstanceIdentifier identifying the instance containing the DataElement to lock</param>
    /// <param name="dataGuid">Id of the DataElement to lock</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    Task<DataElement> LockDataElement(
        InstanceIdentifier instanceIdentifier,
        Guid dataGuid,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Lock data element in storage
    /// </summary>
    /// <param name="instanceIdentifier">InstanceIdentifier identifying the instance containing the DataElement to lock</param>
    /// <param name="dataGuid">Id of the DataElement to lock</param>
    Task<DataElement> LockDataElement(InstanceIdentifier instanceIdentifier, Guid dataGuid) =>
        LockDataElement(instanceIdentifier, dataGuid, null, default);

    /// <summary>
    /// Unlock data element in storage
    /// </summary>
    /// <param name="instanceIdentifier">InstanceIdentifier identifying the instance containing the DataElement to unlock</param>
    /// <param name="dataGuid">Id of the DataElement to unlock</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    Task<DataElement> UnlockDataElement(
        InstanceIdentifier instanceIdentifier,
        Guid dataGuid,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Unlock data element in storage
    /// </summary>
    /// <param name="instanceIdentifier">InstanceIdentifier identifying the instance containing the DataElement to unlock</param>
    /// <param name="dataGuid">Id of the DataElement to unlock</param>
    Task<DataElement> UnlockDataElement(InstanceIdentifier instanceIdentifier, Guid dataGuid) =>
        UnlockDataElement(instanceIdentifier, dataGuid, null, default);
}

/// <summary>
/// Extension methods for IDataClient
/// </summary>
public static class IDataClientExtensions
{
    /// <summary>
    /// Gets the deserialized form data
    /// </summary>
    /// <typeparam name="T">The type</typeparam>
    /// <param name="dataClient">The data client</param>
    /// <param name="instance">The instance</param>
    /// <param name="dataElement">The data element</param>
    /// <param name="authenticationMethod">An optional specification of the authentication method to use for requests</param>
    /// <param name="cancellationToken">An optional cancellation token</param>
    public static async Task<T> GetFormData<T>(
        this IDataClient dataClient,
        Instance instance,
        DataElement dataElement,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        object formData = await dataClient.GetFormData(instance, dataElement, authenticationMethod, cancellationToken);

        if (formData is T typedFormData)
        {
            return typedFormData;
        }

        throw new InvalidCastException(
            $"Failed to cast form data of type {formData?.GetType().FullName ?? "null"} to requested type {typeof(T).FullName}"
        );
    }
}
