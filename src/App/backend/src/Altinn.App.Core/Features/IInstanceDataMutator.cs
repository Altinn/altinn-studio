using Altinn.App.Core.Features.FileAnalysis;
using Altinn.App.Core.Features.Validation;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Models;
using KeyValueEntry = Altinn.Platform.Storage.Interface.Models.KeyValueEntry;

namespace Altinn.App.Core.Features;

/// <summary>
/// Extension of the IInstanceDataAccessor that allows for adding, updating and removing data elements,
/// and also indicate that it is OK to mutate the models
/// </summary>
/// <remarks>
/// Changes to <c>Instance.DataValues</c> and <c>Instance.PresentationTexts</c> are saved with the other changes.
/// Only the keys that changed are sent, and a key set to null or an empty string is removed. Changing a key that
/// <c>dataFields</c> or <c>presentationFields</c> in applicationmetadata.json derives fails the save.
/// </remarks>
public interface IInstanceDataMutator : IInstanceDataAccessor
{
    /// <summary>
    /// Add a new data element with app logic to the instance of this accessor
    /// </summary>
    /// <remarks>
    /// Serialization of data is done immediately, so the data object should be in a valid state.
    /// </remarks>
    /// <throws>Throws an InvalidOperationException if the dataType is not found in applicationmetadata</throws>
    FormDataChange AddFormDataElement(string dataTypeId, object model);

    /// <summary>
    /// Add a new data element with app logic to the instance of this accessor
    /// </summary>
    /// <remarks>
    /// Serialization of data is done immediately, so the data object should be in a valid state.
    /// </remarks>
    /// <throws>Throws an InvalidOperationException if the dataType is not found in applicationmetadata</throws>
    FormDataChange AddFormDataElement(DataType dataType, object model) => AddFormDataElement(dataType.Id, model);

    /// <summary>
    /// Add a new data element without app logic to the instance.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Saving to storage is not done until the instance is saved, so mutations to data might or might not be sent to storage.
    /// </para>
    /// <para>
    /// <c>generatedFromTask</c> marks the element for automatic deletion when the process (re-)enters that task.
    /// Use it for regenerable artifacts whose lifetime should follow the task, and leave it unset to manage the
    /// element's lifecycle explicitly/manually.
    /// </para>
    /// </remarks>
    BinaryDataChange AddBinaryDataElement(
        string dataTypeId,
        string contentType,
        string? filename,
        ReadOnlyMemory<byte> bytes,
        string? generatedFromTask = null,
        List<KeyValueEntry>? metadata = null
    );

    /// <summary>
    /// Add a new data element without app logic to the instance.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Saving to storage is not done until the instance is saved, so mutations to data might or might not be sent to storage.
    /// </para>
    /// <para>
    /// <c>generatedFromTask</c> marks the element for automatic deletion when the process (re-)enters that task.
    /// Use it for regenerable artifacts whose lifetime should follow the task, and leave it unset to manage the
    /// element's lifecycle explicitly/manually.
    /// </para>
    /// </remarks>
    BinaryDataChange AddBinaryDataElement(
        DataType dataType,
        string contentType,
        string? filename,
        ReadOnlyMemory<byte> bytes,
        string? generatedFromTask = null,
        List<KeyValueEntry>? metadata = null
    ) => AddBinaryDataElement(dataType.Id, contentType, filename, bytes, generatedFromTask, metadata);

    /// <summary>
    /// Replace the binary content of an existing binary data element.
    /// </summary>
    /// <remarks>
    /// Saving to storage is not done until the instance is saved, so mutations to data might or might not be sent to storage.
    /// </remarks>
    BinaryDataChange UpdateBinaryDataElement(
        DataElementIdentifier dataElementIdentifier,
        string contentType,
        ReadOnlyMemory<byte> bytes
    );

    /// <summary>
    /// Remove a data element from the instance.
    ///
    /// Actual removal from storage is not done until the instance is saved.
    /// </summary>
    void RemoveDataElement(DataElementIdentifier dataElementIdentifier);

    /// <summary>
    /// Stop processing the request with current changes and return a BadRequest with the following issues
    /// This is intended to be an alternative to a <see cref="IFileAnalyzer"/> <see cref="IFileValidator"/>
    /// pair to ensure that new binary data is not saved if the data is not valid.
    /// </summary>
    /// <param name="validationIssues"></param>
    void AbandonAllChanges(IEnumerable<ValidationIssue> validationIssues);

    /// <summary>
    /// The data elements staged for creation, which saving the changes creates.
    /// </summary>
    internal IEnumerable<DataElement> GetDataElementsStagedForCreation() => [];
}

/// <summary>
/// Extension methods for <see cref="IInstanceDataMutator"/>
/// </summary>
public static class IInstanceDataMutatorExtensions
{
    /// <summary>
    /// Replace the form data of a data element with <paramref name="model"/>,
    /// through <see cref="IFormDataWrapper.ReplaceBackingData"/>.
    /// </summary>
    /// <remarks>
    /// The model is not copied: later calls to <see cref="IInstanceDataAccessor.GetFormData"/> return it, and changes
    /// to it are saved. Like reassigning any other object in the data model, references to the previous model are no
    /// longer the form.
    /// </remarks>
    /// <exception cref="ArgumentException">If <paramref name="model"/> is not of exactly the class of the data type</exception>
    public static async Task ReplaceFormData(
        this IInstanceDataMutator dataMutator,
        DataElementIdentifier dataElementIdentifier,
        object model
    )
    {
        var formData = await dataMutator.GetFormDataWrapper(dataElementIdentifier);
        formData.ReplaceBackingData(model);
    }
}
