using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.Data;

/// <summary>
/// Removes row ids and hidden data from the form data of a task, as the end of the task does.
/// </summary>
internal sealed class TaskFormDataCleaner(
    IAppResources appResources,
    ILayoutEvaluatorStateInitializer layoutEvaluatorStateInitializer,
    IOptions<AppSettings> appSettings,
    IDataElementAccessChecker dataElementAccessChecker
)
{
    /// <summary>
    /// Cleans the task's form data that the caller can read, except the elements in <paramref name="leaveUnchanged"/>,
    /// and returns the elements it cleaned.
    /// </summary>
    public async Task<List<(DataElement DataElement, DataType DataType)>> Clean(
        IInstanceDataMutator dataMutator,
        string taskId,
        IReadOnlySet<DataElementIdentifier>? leaveUnchanged = null,
        string? language = null
    )
    {
        List<(DataElement DataElement, DataType DataType)> elements = [];
        foreach (var (dataType, dataElement) in dataMutator.GetDataElementsWithFormDataForTask(taskId))
        {
            if (
                leaveUnchanged?.Contains(dataElement) is true
                || await dataElementAccessChecker.CanRead(dataMutator.Instance, dataType) is false
            )
            {
                continue;
            }

            elements.Add((dataElement, dataType));
        }

        if (elements.Count == 0)
        {
            return elements;
        }

        await Task.WhenAll(
            elements.Select(async element =>
                (await dataMutator.GetFormDataWrapper(element.DataElement)).RemoveAltinnRowIds()
            )
        );

        // Without layouts for the task there are no components, so nothing is hidden.
        if (appSettings.Value?.RemoveHiddenData == true && appResources.GetLayoutSettingsForFolder(taskId) is not null)
        {
            // The layouts can bind to every data model of the task, so this removes hidden data from all of them.
            LayoutEvaluatorState evaluationState = await layoutEvaluatorStateInitializer.Init(
                dataMutator,
                taskId,
                gatewayAction: null,
                language
            );
            List<DataReference> hiddenFields = await LayoutEvaluator.GetHiddenFieldsForRemoval(
                evaluationState,
                evaluateRemoveWhenHidden: true
            );

            // Fields with higher row numbers are removed first, so a removed row does not move the fields after it.
            foreach (DataReference field in LayoutEvaluator.OrderByListIndexReverse(hiddenFields))
            {
                if (leaveUnchanged?.Contains(field.DataElementIdentifier) is not true)
                {
                    await evaluationState.RemoveDataField(field, RowRemovalOption.DeleteRow);
                }
            }
        }

        return elements;
    }
}
