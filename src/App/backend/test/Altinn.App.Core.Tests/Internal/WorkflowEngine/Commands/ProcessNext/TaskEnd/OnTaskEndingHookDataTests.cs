using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Features.Validation.Default;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;

/// <summary>
/// Handlers that run in the same hook step share one unit of work, against a real one and a fake Storage.
/// </summary>
public sealed class OnTaskEndingHookDataTests
{
    private const int InstanceOwnerPartyId = 1337;
    private const string EndingTask = "Task_1";
    private const string LaterTask = "Task_2";

    [Fact]
    public async Task HandlersThatGetOrAddTheSameForm_ShareOneDataElement()
    {
        var services = new MockedServiceCollection();
        services.AddDataType<Summary>("summary", ["application/json"], maxCount: 1, taskId: LaterTask);
        services.Services.AddSingleton<IOnTaskEndingHandler>(new GetOrAddHandler(s => s.First = "first"));
        services.Services.AddSingleton<IOnTaskEndingHandler>(new GetOrAddHandler(s => s.Second = "second"));
        await using WrappedServiceProvider serviceProvider = services.BuildServiceProvider();
        InstanceDataUnitOfWork unitOfWork = await CreateUnitOfWork(services, serviceProvider);

        WorkflowEngineCommandResult result = await RunHookStep(serviceProvider, unitOfWork);
        await Save(unitOfWork);

        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.Empty(
            await new DefaultTaskValidator(serviceProvider.GetRequiredService<IAppMetadata>()).ValidateTask(
                unitOfWork.Instance,
                LaterTask,
                language: null
            )
        );
        Summary summary = Assert.Single(await unitOfWork.GetAllFormData<Summary>());
        Assert.Equal(("first", "second"), (summary.First, summary.Second));
    }

    private static async Task<InstanceDataUnitOfWork> CreateUnitOfWork(
        MockedServiceCollection services,
        IServiceProvider serviceProvider
    )
    {
        var instance = new Instance
        {
            Id = $"{InstanceOwnerPartyId}/{Guid.NewGuid()}",
            AppId = $"{MockedServiceCollection.Org}/{MockedServiceCollection.App}",
            Org = MockedServiceCollection.Org,
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Data = [],
            Process = new ProcessState
            {
                Status = ProcessStatus.Processing,
                CurrentTask = new ProcessElementInfo { ElementId = EndingTask },
            },
        };
        services.Storage.AddInstance(instance);
        return await serviceProvider
            .GetRequiredService<InstanceDataUnitOfWorkInitializer>()
            .Init(
                JsonSerializer.Deserialize<Instance>(JsonSerializer.SerializeToUtf8Bytes(instance))!,
                new StorageVersionMetadata(InstanceVersion: 1, ProcessStateVersion: 1),
                EndingTask,
                language: null
            );
    }

    private static Task<WorkflowEngineCommandResult> RunHookStep(
        IServiceProvider serviceProvider,
        InstanceDataUnitOfWork unitOfWork
    ) =>
        new OnTaskEndingHook(serviceProvider).Execute(
            new UnitOfWorkCommandContext
            {
                StateCarry = new(),
                AppId = new AppIdentifier(MockedServiceCollection.Org, MockedServiceCollection.App),
                InstanceId = new InstanceIdentifier(unitOfWork.Instance),
                InstanceDataMutator = unitOfWork,
                CancellationToken = CancellationToken.None,
                Actor = new Actor { UserId = 1337 },
                Payload = new AppCallbackPayload
                {
                    CommandKey = OnTaskEndingHook.Key,
                    State = "{}",
                    WorkflowId = Guid.NewGuid(),
                    StepId = Guid.NewGuid(),
                    ExecutionReferenceTime = new DateTimeOffset(2025, 3, 14, 9, 26, 53, TimeSpan.Zero),
                },
            }
        );

    private static Task Save(InstanceDataUnitOfWork unitOfWork) =>
        unitOfWork.SaveWorkflowOwnedAggregate(
            unitOfWork.GetDataElementChanges(initializeAltinnRowId: false),
            Guid.NewGuid().ToString(),
            callerResult: null,
            CancellationToken.None
        );

    private sealed class GetOrAddHandler(Action<Summary> write) : IOnTaskEndingHandler
    {
        public bool ShouldRunForTask(string taskId) => taskId == EndingTask;

        public async Task<HandlerResult> Execute(OnTaskEndingContext context)
        {
            IInstanceDataMutator dataMutator = context.InstanceDataMutator;
            Summary? summary = await dataMutator.GetFormData<Summary>();
            if (summary is null)
            {
                summary = new Summary();
                dataMutator.AddFormDataElement("summary", summary);
            }

            write(summary);
            return HandlerResult.Success();
        }
    }

    public sealed class Summary
    {
        public string? First { get; set; }

        public string? Second { get; set; }
    }
}
