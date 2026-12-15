using System.Security.Claims;
using System.Text.Json;
using Altinn.App.Api.Controllers;
using Altinn.App.Api.Infrastructure.Authentication;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;

namespace Altinn.App.Api.Tests.Controllers;

/// <summary>
/// Logs through the process-wide <see cref="UnknownEngineValues.Shared"/>, which every callback in this assembly
/// also drains. The collection keeps those from running at the same time.
/// </summary>
[Collection(nameof(UnknownEngineValuesCallbackCollection))]
public class WorkflowEngineCallbackControllerUnknownValuesTests
{
    [Fact]
    public async Task Callback_WithAReasonThisVersionDoesNotKnow_LogsAWarningNamingIt()
    {
        string unknownReason = $"Superseded{Guid.NewGuid():N}";
        AppCallbackMailbox? mailbox = JsonSerializer.Deserialize<AppCallbackMailbox>(
            $$"""{ "id": "{{Guid.NewGuid()}}", "seq": 1, "disposedReason": "{{unknownReason}}" }""",
            JsonSerializerOptions.Web
        );
        var logger = new FakeLogger<WorkflowEngineCallbackController>();
        IOptions<AppSettings> settings = Options.Create(
            new AppSettings { CacheFormDataInWorkflowState = false, EncryptWorkflowEngineData = false }
        );
        var encryptor = new WorkflowDataEncryptor(null!, settings, null!);
        await using ServiceProvider services = new ServiceCollection()
            .AddSingleton(encryptor)
            .AddSingleton(
                new WorkflowCallbackStateService(null!, null!, null!, null!, null!, encryptor, settings, null!)
            )
            .BuildServiceProvider();
        var actor = new Actor
        {
            UserId = 42,
            AuthenticationLevel = 2,
            Language = "nb",
        };
        var controller = new WorkflowEngineCallbackController(services, logger)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [
                                new Claim(
                                    JwtClaimTypes.WorkflowCallback.Actor,
                                    WorkflowCallbackActorClaim.Serialize(actor)
                                ),
                            ],
                            WorkflowEngineCallbackDefaults.AuthenticationScheme
                        )
                    ),
                },
            },
        };

        // The payload carries no state, so the controller refuses it, after the warning.
        await controller.ExecuteCommand(
            "ttd",
            "app",
            1337,
            Guid.NewGuid(),
            "SomeCommand",
            new AppCallbackPayload
            {
                CommandKey = "SomeCommand",
                WorkflowId = Guid.NewGuid(),
                StepId = Guid.NewGuid(),
                ExecutionReferenceTime = DateTimeOffset.UnixEpoch,
                Mailbox = mailbox,
            },
            CancellationToken.None
        );

        FakeLogRecord warning = Assert.Single(
            logger.Collector.GetSnapshot(),
            record => record.Message.Contains(unknownReason, StringComparison.Ordinal)
        );
        Assert.Equal(LogLevel.Warning, warning.Level);
    }
}

[CollectionDefinition(nameof(UnknownEngineValuesCallbackCollection), DisableParallelization = true)]
public class UnknownEngineValuesCallbackCollection;
