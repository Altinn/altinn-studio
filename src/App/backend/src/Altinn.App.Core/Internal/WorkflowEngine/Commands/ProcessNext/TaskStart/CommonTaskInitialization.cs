using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.DataProcessing;
using Altinn.App.Core.Features.Process;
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
/// <param name="Prefill">
/// <c>null</c> in steps this version plans: the prefill travels in the callback state instead. Versions up to
/// 9.0.0-preview.17 put it here, so a step they planned and this version runs still gets it.
/// </param>
internal sealed record CommonTaskInitializationPayload(Dictionary<string, string>? Prefill) : CommandRequestPayload;

/// <summary>
/// Creates the task's auto-created form data, prefilled. The prefill from the request that created the instance
/// travels in the state carry: service tasks pass it on, and the first task that is not one uses it up.
/// </summary>
internal sealed class CommonTaskInitialization : WorkflowEngineCommandBase<CommonTaskInitializationPayload>
{
    public static string Key => "CommonTaskInitialization";

    public override string GetKey() => Key;

    private readonly IAppMetadata _appMetadata;
    private readonly IPrefill _prefillService;
    private readonly IAppModel _appModel;
    private readonly AppImplementationFactory _appImplementationFactory;
    private readonly IServiceProvider _serviceProvider;

    public CommonTaskInitialization(
        IAppMetadata appMetadata,
        IPrefill prefillService,
        IAppModel appModel,
        IServiceProvider serviceProvider
    )
    {
        _appMetadata = appMetadata;
        _prefillService = prefillService;
        _appModel = appModel;
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
        _serviceProvider = serviceProvider;
    }

    public override async Task<WorkflowEngineCommandResult> Execute(
        WorkflowEngineCommandContext context,
        CommonTaskInitializationPayload payload
    )
    {
        ApplicationMetadata applicationMetadata = _appMetadata.ApplicationMetadata;
        IInstanceDataMutator instanceDataMutator = context.InstanceDataMutator;
        Instance instance = instanceDataMutator.Instance;
        string taskId = instance.Process.CurrentTask.ElementId;
        Dictionary<string, string>? prefill = context.StateCarry.Prefill is { } carried
            ? new(carried)
            : payload.Prefill;
        var created = new List<DataElementChange>();

        foreach (
            DataType dataType in applicationMetadata.DataTypes.Where(dt =>
                dt.IsBoundToTask(taskId) && dt.AppLogic?.AutoCreate == true
            )
        )
        {
            DataElement? dataElement = instance.Data?.Find(d => d.DataType == dataType.Id);
            if (dataElement != null)
            {
                continue;
            }

            object data = _appModel.Create(dataType.AppLogic.ClassRef);

            await _prefillService.PrefillDataModel(instance.InstanceOwner.PartyId, dataType.Id, data, prefill);
            var instantiationProcessor = _appImplementationFactory.GetRequired<IInstantiationProcessor>();
            await instantiationProcessor.DataCreation(instanceDataMutator, data, prefill);

            if (instanceDataMutator.AddFormDataElement(dataType.Id, data) is { } change)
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

        if (prefill is not null && !IsServiceTask(instance.Process.CurrentTask.AltinnTaskType))
        {
            context.StateCarry.RecordPrefillUsed();
        }

        return new SuccessfulWorkflowEngineCommandResult();
    }

    private bool IsServiceTask(string? altinnTaskType) =>
        altinnTaskType is not null && _appImplementationFactory.FindServiceTask(altinnTaskType) is not null;
}
