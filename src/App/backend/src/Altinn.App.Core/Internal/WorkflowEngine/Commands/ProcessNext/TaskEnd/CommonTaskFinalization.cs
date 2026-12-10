using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;

internal sealed class CommonTaskFinalization : IWorkflowEngineCommand
{
    public static string Key => "CommonTaskFinalization";

    public string GetKey() => Key;

    private readonly IAppMetadata _appMetadata;
    private readonly IAppModel _appModel;
    private readonly TaskFormDataCleaner _taskFormDataCleaner;

    public CommonTaskFinalization(IAppMetadata appMetadata, IAppModel appModel, TaskFormDataCleaner taskFormDataCleaner)
    {
        _appMetadata = appMetadata;
        _appModel = appModel;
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

            List<(DataElement DataElement, DataType DataType)> cleaned = await _taskFormDataCleaner.Clean(
                dataMutator,
                taskId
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
