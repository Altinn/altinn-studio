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

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;

internal sealed class CommonTaskFinalization : IWorkflowEngineCommand
{
    public static string Key => "CommonTaskFinalization";

    public string GetKey() => Key;

    private readonly IAppMetadata _appMetadata;
    private readonly IAppModel _appModel;
    private readonly IProcessReader _processReader;
    private readonly ISignDocumentManager _signDocumentManager;
    private readonly TaskFormDataCleaner _taskFormDataCleaner;

    public CommonTaskFinalization(
        IAppMetadata appMetadata,
        IAppModel appModel,
        IProcessReader processReader,
        ISignDocumentManager signDocumentManager,
        TaskFormDataCleaner taskFormDataCleaner
    )
    {
        _appMetadata = appMetadata;
        _appModel = appModel;
        _processReader = processReader;
        _signDocumentManager = signDocumentManager;
        _taskFormDataCleaner = taskFormDataCleaner;
    }

    public async Task<WorkflowEngineCommandResult> Execute(WorkflowEngineCommandContext parameters)
    {
        IInstanceDataMutator dataMutator = parameters.InstanceDataMutator;
        Instance instance = dataMutator.Instance;
        string taskId = instance.Process.CurrentTask.ElementId;

        try
        {
            ApplicationMetadata applicationMetadata = _appMetadata.ApplicationMetadata;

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
    /// The form data whose bytes still have the hash that a sign document of the task holds for it. A task that signs
    /// no form data of its own reads no sign documents.
    /// </summary>
    private async Task<HashSet<DataElementIdentifier>> GetFormDataStillAsSigned(
        IInstanceDataAccessor dataAccessor,
        ApplicationMetadata applicationMetadata,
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
        HashSet<DataElementIdentifier> stillAsSigned = [];
        foreach (SignDocument.DataElementSignature signature in signDocuments.SelectMany(d => d.DataElementSignatures))
        {
            // Only form data is cleaned, so other signed data is not read.
            DataElement? dataElement = dataAccessor.Instance.Data.Find(d => d.Id == signature.DataElementId);
            if (dataElement is null || dataAccessor.GetDataType(dataElement.DataType).AppLogic?.ClassRef is null)
            {
                continue;
            }

            ReadOnlyMemory<byte> data = await dataAccessor.GetBinaryData(dataElement);
            if (SignatureHashHelper.ComputeHash(data.Span) == signature.Sha256Hash)
            {
                stillAsSigned.Add(dataElement);
            }
        }

        return stillAsSigned;
    }

    private async Task RemoveShadowFields(
        IInstanceDataMutator dataMutator,
        ApplicationMetadata applicationMetadata,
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
                DataType? saveToDataType = applicationMetadata.DataTypes.Find(dt =>
                    dt.Id == dataType.AppLogic.ShadowFields.SaveToDataType
                );
                if (saveToDataType == null)
                {
                    throw new ProcessException(
                        $"SaveToDataType {dataType.AppLogic.ShadowFields.SaveToDataType} not found"
                    );
                }

                Type saveToModelType = _appModel.GetModelType(saveToDataType.AppLogic.ClassRef);

                object updatedData =
                    JsonSerializer.Deserialize(serializedData, saveToModelType)
                    ?? throw new JsonException(
                        "Could not deserialize back datamodel after removing shadow fields. Data was \"null\""
                    );
                // Save a new data element with the cleaned data without shadow fields.
                dataMutator.AddFormDataElement(saveToDataType.Id, updatedData);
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
