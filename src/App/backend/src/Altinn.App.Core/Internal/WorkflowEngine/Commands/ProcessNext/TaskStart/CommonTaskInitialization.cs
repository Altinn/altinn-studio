using System.Text.Json.Serialization;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.DataProcessing;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Prefill;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;

/// <summary>
/// Payload for the CommonTaskInitialization command.
/// </summary>
/// <param name="Prefill">Prefill data for the initial task start. Null for subsequent task transitions.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CommonTaskInitializationPayload(Dictionary<string, string>? Prefill = null)
    : CommandRequestPayload;

internal sealed class CommonTaskInitialization : UnitOfWorkCommandBase<CommonTaskInitializationPayload>
{
    public static string Key => "CommonTaskInitialization";

    public override string GetKey() => Key;

    private readonly IAppFiles _appFiles;
    private readonly IPrefill _prefillService;
    private readonly IAppModel _appModel;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly IServiceProvider _serviceProvider;

    public CommonTaskInitialization(
        IAppFiles appFiles,
        IPrefill prefillService,
        IAppModel appModel,
        IServiceProvider serviceProvider
    )
    {
        _appFiles = appFiles;
        _prefillService = prefillService;
        _appModel = appModel;
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
        _serviceProvider = serviceProvider;
    }

    public override async Task<WorkflowEngineCommandResult> Execute(
        UnitOfWorkCommandContext context,
        CommonTaskInitializationPayload payload
    )
    {
        IInstanceDataMutator instanceDataMutator = context.InstanceDataMutator;
        Instance instance = instanceDataMutator.Instance;
        string taskId = instance.Process.CurrentTask.ElementId;
        var created = new List<DataElementChange>();

        foreach (var dataType in _appFiles.ApplicationMetadata.DataTypes)
        {
            string dataTypeId = dataType.Id;
            if (!dataType.IsBoundToTask(taskId) || dataType.AppLogic is not { AutoCreate: true } appLogic)
            {
                continue;
            }

            DataElement? dataElement = instance.Data?.Find(d => d.DataType == dataTypeId);
            if (dataElement != null)
            {
                continue;
            }

            object data = _appModel.Create(
                appLogic.ClassRef
                    ?? throw new ApplicationConfigException($"Data type '{dataTypeId}' has autoCreate but no classRef")
            );

            await _prefillService.PrefillDataModel(instance.InstanceOwner.PartyId, dataTypeId, data, payload.Prefill);
            var instantiationProcessor = _appImplementationFactory.GetRequired<IInstantiationProcessor>();
            await instantiationProcessor.DataCreation(instanceDataMutator, data, payload.Prefill);

            if (instanceDataMutator.AddFormDataElement(dataTypeId, data) is { } change)
            {
                created.Add(change);
            }
        }

        if (created.Count > 0)
        {
            // The elements are calculated here, as task start saves them without running the data write processors,
            // so the form loads with the values it would calculate itself
            var calculator = _serviceProvider.GetRequiredService<DataModelFieldCalculator>();
            await calculator.Calculate(instanceDataMutator, taskId, new DataElementChanges(created));
        }

        return new SuccessfulWorkflowEngineCommandResult();
    }
}
