using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Signing.Helpers;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;

internal sealed class CommonTaskFinalization : IUnitOfWorkCommand
{
    public static string Key => "CommonTaskFinalization";

    public string GetKey() => Key;

    private readonly IAppFiles _appFiles;
    private readonly IAppModel _appModel;
    private readonly IProcessReader _processReader;
    private readonly ISignDocumentManager _signDocumentManager;
    private readonly TaskFormDataCleaner _taskFormDataCleaner;

    public CommonTaskFinalization(
        IAppFiles appFiles,
        IAppModel appModel,
        IProcessReader processReader,
        ISignDocumentManager signDocumentManager,
        TaskFormDataCleaner taskFormDataCleaner
    )
    {
        _appFiles = appFiles;
        _appModel = appModel;
        _processReader = processReader;
        _signDocumentManager = signDocumentManager;
        _taskFormDataCleaner = taskFormDataCleaner;
    }

    public async Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext parameters)
    {
        IInstanceDataMutator dataMutator = parameters.InstanceDataMutator;
        Instance instance = dataMutator.Instance;
        string taskId = instance.Process.CurrentTask.ElementId;

        try
        {
            Immutable.ApplicationMetadata applicationMetadata = _appFiles.ApplicationMetadata;

            // Signed data stays as it was signed. Data changed since the sign is cleaned like other form data: its
            // signature no longer matches anyway, and only a signing task's hash validation refuses that.
            HashSet<DataElementIdentifier> stillAsSigned = await GetFormDataStillAsSigned(
                dataMutator,
                applicationMetadata,
                taskId,
                parameters.CancellationToken
            );
            List<(DataElement DataElement, DataType DataType)> cleaned = await _taskFormDataCleaner.Clean(
                dataMutator,
                taskId,
                leaveUnchanged: stillAsSigned
            );

            await Task.WhenAll(
                cleaned.Select(element =>
                    RemoveShadowFields(dataMutator, applicationMetadata, element.DataElement, element.DataType)
                )
            );

            return new SuccessfulWorkflowEngineCommandResult();
        }
        catch (Exception ex)
        {
            return FailedWorkflowEngineCommandResult.Retryable(ex);
        }
    }

    /// <summary>
    /// The task's own form data whose bytes still have a hash that a sign document of the task holds for it. A task
    /// that signs no form data of its own reads no sign documents.
    /// </summary>
    private async Task<HashSet<DataElementIdentifier>> GetFormDataStillAsSigned(
        IInstanceDataAccessor dataAccessor,
        Immutable.ApplicationMetadata applicationMetadata,
        string taskId,
        CancellationToken cancellationToken
    )
    {
        AltinnSignatureConfiguration? signatureConfiguration = _processReader
            .GetAltinnTaskExtension(taskId)
            ?.SignatureConfiguration;
        if (
            signatureConfiguration?.SignatureDataType is null
            || !SignatureConfigurationHelper.SignsOwnFormData(signatureConfiguration, applicationMetadata, taskId)
        )
        {
            return [];
        }

        List<SignDocument> signDocuments = await _signDocumentManager.GetSignDocuments(
            dataAccessor,
            signatureConfiguration,
            cancellationToken
        );
        ILookup<string, string> recordedHashes = signDocuments
            .SelectMany(d => d.DataElementSignatures)
            .ToLookup(s => s.DataElementId, s => s.Sha256Hash);

        // Only the task's own form data is cleaned, so only that is read, even when a sign also covers earlier forms.
        (DataElement Element, string Hash)[] hashed = await Task.WhenAll(
            dataAccessor
                .GetDataElementsWithFormDataForTask(taskId)
                .Where(element => recordedHashes.Contains(element.dataElement.Id))
                .Select(async element =>
                    (
                        element.dataElement,
                        SignatureHashHelper.ComputeHash((await dataAccessor.GetBinaryData(element.dataElement)).Span)
                    )
                )
        );

        return hashed
            .Where(h => recordedHashes[h.Element.Id].Contains(h.Hash))
            .Select(h => (DataElementIdentifier)h.Element)
            .ToHashSet();
    }

    private async Task RemoveShadowFields(
        IInstanceDataMutator dataMutator,
        Immutable.ApplicationMetadata applicationMetadata,
        DataElement dataElement,
        DataType dataType
    )
    {
        var formDataWrapper = await dataMutator.GetFormDataWrapper(dataElement);
        var data = formDataWrapper.BackingData<object>();

        // TODO: Use reflection or code generation instead of JsonSerializer
        if (dataType.AppLogic?.ShadowFields?.Prefix != null)
        {
            string serializedData = JsonSerializerIgnorePrefix.Serialize(data, dataType.AppLogic.ShadowFields.Prefix);
            if (dataType.AppLogic.ShadowFields.SaveToDataType != null)
            {
                // Save the shadow fields to another data type
                string saveToDataTypeId = dataType.AppLogic.ShadowFields.SaveToDataType;
                if (
                    !applicationMetadata.DataTypes.TryGetValue(saveToDataTypeId, out var saveToDataType)
                    || saveToDataType.AppLogic?.ClassRef is not { } saveToClassRef
                )
                {
                    throw new ProcessException($"SaveToDataType {saveToDataTypeId} not found");
                }

                Type saveToModelType = _appModel.GetModelType(saveToClassRef);

                object updatedData =
                    JsonSerializer.Deserialize(serializedData, saveToModelType)
                    ?? throw new JsonException(
                        "Could not deserialize back datamodel after removing shadow fields. Data was \"null\""
                    );
                // Save a new data element with the cleaned data without shadow fields.
                dataMutator.AddFormDataElement(saveToDataTypeId, updatedData);
            }
            else
            {
                // Remove the shadow fields from the data using JsonSerializer
                var newData =
                    JsonSerializer.Deserialize(serializedData, data.GetType())
                    ?? throw new JsonException(
                        "Could not deserialize back datamodel after removing shadow fields. Data was \"null\""
                    );
                formDataWrapper.ReplaceBackingData(newData);
            }
        }
    }
}
