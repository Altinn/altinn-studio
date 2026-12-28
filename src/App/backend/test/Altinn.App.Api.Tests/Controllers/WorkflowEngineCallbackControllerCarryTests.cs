using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

/// <summary>
/// The controller's half of the state carry: restored from the incoming blob, handed to the command,
/// written back into the returned blob.
/// </summary>
public class WorkflowEngineCallbackControllerCarryTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";
    private const int InstanceOwnerPartyId = 500600;

    private static readonly Guid _mintedMailboxId = new("018f4e00-0000-7000-8000-0000000000cc");
    private static readonly DateTimeOffset _deadline = new(2026, 8, 30, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The external stage's item index the tests key the carried mailbox on.</summary>
    private const int StageIndex = 0;

    public WorkflowEngineCallbackControllerCarryTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    private sealed class CarryProbeCommand : ISnapshotCommand
    {
        public static string Key => "CarryProbe";

        public string GetKey() => Key;

        public Task<WorkflowEngineCommandResult> Execute(SnapshotCommandContext context)
        {
            context.Instance.Process.CurrentTask.ElementId = "Changed";
            context.StateCarry.RecordMailbox(StageIndex, _mintedMailboxId, _deadline);
            return Task.FromResult<WorkflowEngineCommandResult>(new SuccessfulWorkflowEngineCommandResult());
        }
    }

    private static Instance CreateInstance(Guid instanceGuid) =>
        new()
        {
            Id = $"{InstanceOwnerPartyId}/{instanceGuid}",
            AppId = $"{Org}/{App}",
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Data = [],
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
        };

    private async Task<(string Incoming, string Returned)> RunCallback(Guid? incomingMailboxId)
    {
        var instanceGuid = Guid.NewGuid();
        using HttpClient client = GetRootedClient(
            Org,
            App,
            configureServices: services => services.AddSingleton<IWorkflowEngineCommand, CarryProbeCommand>()
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Services.GenerateCallbackToken(instanceGuid, commandKeys: [CarryProbeCommand.Key])
        );
        var signer = Services.GetRequiredService<WorkflowStateSigner>();

        var incoming = new WorkflowCallbackState
        {
            Instance = CreateInstance(instanceGuid),
            InstanceVersion = 9,
            ProcessStateVersion = 4,
            FormData = [],
            Mailboxes = incomingMailboxId is { } carried
                ? new Dictionary<string, CarriedMailbox>
                {
                    ["0"] = new CarriedMailbox { Id = carried, Deadline = _deadline },
                }
                : null,
        };
        var payload = new AppCallbackPayload
        {
            CommandKey = CarryProbeCommand.Key,
            ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
            WorkflowId = Guid.NewGuid(),
            StepId = Guid.NewGuid(),
            // Indented so re-serializing the state would change its bytes.
            State = signer.Sign(
                JsonSerializer.Serialize(incoming, new JsonSerializerOptions { WriteIndented = true }),
                SigningDomain.CallbackState
            ),
        };

        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"{Org}/{App}/instances/{InstanceOwnerPartyId}/{instanceGuid}/workflow-engine-callbacks/{CarryProbeCommand.Key}",
            content
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var callbackResponse = JsonSerializer.Deserialize<AppCallbackResponse>(
            await response.Content.ReadAsStringAsync(),
            JsonSerializerOptions
        );
        Assert.NotNull(callbackResponse?.State);

        return (payload.State, callbackResponse.State);
    }

    [Fact]
    public async Task SnapshotCommand_RecordingAMailbox_DiscardsInstanceChanges()
    {
        (_, string state) = await RunCallback(incomingMailboxId: null);

        var returned = JsonSerializer.Deserialize<WorkflowCallbackState>(Services.OpenCallbackState(state));
        Assert.NotNull(returned);
        Assert.Equal("Task_1", returned.Instance.Process?.CurrentTask?.ElementId);
        Assert.Equal(9, returned.InstanceVersion);
        Assert.Equal(4, returned.ProcessStateVersion);
        Assert.NotNull(returned.Mailboxes);
        CarriedMailbox published = Assert.Contains("0", returned.Mailboxes);
        Assert.Equal(_mintedMailboxId, published.Id);
        Assert.Equal(_deadline, published.Deadline);
    }

    [Fact]
    public async Task SnapshotCommand_RecordingTheSameMailbox_EchoesTheOriginalSignedState()
    {
        (string incoming, string returned) = await RunCallback(_mintedMailboxId);

        Assert.Equal(incoming, returned);
    }
}
