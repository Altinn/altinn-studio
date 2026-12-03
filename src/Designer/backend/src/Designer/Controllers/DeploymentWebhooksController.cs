using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Hubs.EntityUpdate;
using Altinn.Studio.Designer.Infrastructure.Maskinporten;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Telemetry;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace Altinn.Studio.Designer.Controllers;

/// <summary>
/// Controller for receiving deployment webhook events from external systems
/// </summary>
[ApiController]
[Authorize(MaskinportenConstants.AuthorizationPolicy)]
[Route(
    "/designer/api/v1/{org}/{app:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/deployments/webhooks"
)]
public class DeploymentWebhooksController : ControllerBase
{
    private readonly IDeployEventRepository _deployEventRepository;
    private readonly IHubContext<EntityUpdatedHub, IEntityUpdateClient> _entityUpdatedHubContext;
    private readonly IDeploymentService _deploymentService;
    private readonly IDeploymentRepository _deploymentRepository;

    /// <summary>
    /// How long an app's first install may keep failing before the service owner hears about it.
    /// </summary>
    private static readonly TimeSpan s_retryNoticeAfter = TimeSpan.FromMinutes(30);

    private readonly AppDeployMetrics _metrics;

    public DeploymentWebhooksController(
        IDeployEventRepository deployEventRepository,
        IHubContext<EntityUpdatedHub, IEntityUpdateClient> entityUpdatedHubContext,
        IDeploymentService deploymentService,
        IDeploymentRepository deploymentRepository,
        AppDeployMetrics metrics
    )
    {
        _deployEventRepository = deployEventRepository;
        _entityUpdatedHubContext = entityUpdatedHubContext;
        _deploymentService = deploymentService;
        _deploymentRepository = deploymentRepository;
        _metrics = metrics;
    }

    /// <summary>
    /// Webhook endpoint for receiving deploy events
    /// </summary>
    /// <param name="org">Organization name</param>
    /// <param name="app">Application name</param>
    /// <param name="request">Deploy event details</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Ok response</returns>
    [HttpPost("events")]
    public async Task<IActionResult> ReceiveDeployEvent(
        string org,
        string app,
        [FromBody] DeployEventRequest request,
        CancellationToken cancellationToken
    )
    {
        HttpContext.SetTargetEnvironment(request.Environment);
        if (!TryParseEventType(request.EventType, out var eventType))
        {
            return BadRequest($"Invalid event type: {request.EventType}");
        }

        var resolveResult = await TryResolveDeploymentAsync(org, app, request, eventType);
        if (resolveResult.ErrorResult != null)
        {
            return resolveResult.ErrorResult;
        }

        var deployment = resolveResult.Deployment!;
        var buildId = resolveResult.BuildId!;
        RootSpan.Of(HttpContext).SetAppDeployBuild(buildId);

        if (deployment.HasFinalEvent)
        {
            return Ok();
        }

        // Flux tries an app's first install again until it succeeds, so a failed attempt doesn't end the deploy.
        if (eventType == DeployEventType.InstallFailed && request.WillRetry)
        {
            eventType = DeployEventType.InstallRetrying;
        }

        var deployEvent = CreateDeployEvent(eventType, request);

        await _deployEventRepository.AddAsync(org, buildId, deployEvent, cancellationToken);
        RecordFinalEvent(deployment, eventType, request);

        if (eventType != DeployEventType.InstallRetrying || IsFirstRetryPastNotice(deployment, request.Timestamp))
        {
            await _deploymentService.SendToSlackAsync(
                org,
                AltinnEnvironment.FromName(request.Environment),
                app,
                eventType,
                buildId,
                deployment.Events.FirstOrDefault()?.Created,
                cancellationToken
            );
        }

        await PublishEntityUpdatedAsync(deployment);

        return Ok();
    }

    /// <summary>
    /// Whether a failed install attempt is the first that comes <see cref="s_retryNoticeAfter"/> or more after the
    /// deploy's first failed attempt. Flux reports every attempt. The service owner hears once that the app hasn't
    /// started, and not about a failure that a later attempt soon fixes, such as while the cluster adds a node.
    /// </summary>
    private static bool IsFirstRetryPastNotice(DeploymentEntity deployment, DateTimeOffset timestamp)
    {
        DateTimeOffset[] earlierAttempts =
        [
            .. deployment.Events.Where(e => e.EventType == DeployEventType.InstallRetrying).Select(e => e.Timestamp),
        ];
        if (earlierAttempts.Length == 0)
        {
            return false;
        }

        DateTimeOffset first = earlierAttempts.Min();
        return timestamp - first >= s_retryNoticeAfter && earlierAttempts.All(t => t - first < s_retryNoticeAfter);
    }

    /// <summary>
    /// Records how the deploy or undeploy ended, once: later copies of a final event return before this, and a
    /// pipeline that did not succeed has already ended it.
    /// </summary>
    private void RecordFinalEvent(DeploymentEntity deployment, DeployEventType eventType, DeployEventRequest request)
    {
        if (!DeploymentEntity.IsFinalEventType(eventType))
        {
            return;
        }

        // The request succeeded even when Flux's result is a failure, so the span keeps its status, as a 4xx would.
        string result = ServiceTelemetry.EnumValue(eventType);
        RootSpan.Of(HttpContext)?.SetTag(ServiceTelemetry.Attributes.AppDeploy.Result, result);
        if (deployment.Events.Any(e => e.EventType == DeployEventType.PipelineFailed))
        {
            return;
        }

        PipelineType type =
            deployment.DeploymentType == DeploymentType.Decommission ? PipelineType.Undeploy : PipelineType.Deploy;
        string? errorType = AppDeployMetrics.IsFluxFailure(eventType) ? result : null;
        _metrics.RecordResult(
            deployment.Org,
            type,
            deployment.EnvName,
            result,
            errorType,
            request.Timestamp.UtcDateTime - deployment.Created
        );

        // Designer asks the runtime to reconcile as soon as it sees the pipeline succeed, which it records as an event.
        // Flux also reconciles on its own, and its result can come before Designer saw the pipeline succeed. Then
        // there is no Flux phase to time.
        DeployEvent? pipelineSucceeded = deployment.Events.FirstOrDefault(e =>
            e.EventType == DeployEventType.PipelineSucceeded
        );
        TimeSpan? fluxDuration = request.Timestamp - pipelineSucceeded?.Timestamp;
        if (fluxDuration >= TimeSpan.Zero)
        {
            _metrics.RecordFlux(deployment.Org, type, deployment.EnvName, result, errorType, fluxDuration.Value);
        }
    }

    private static bool TryParseEventType(string eventTypeString, out DeployEventType eventType)
    {
        return Enum.TryParse(eventTypeString, out eventType);
    }

    private record DeploymentResolveResult(DeploymentEntity? Deployment, string? BuildId, IActionResult? ErrorResult);

    private async Task<DeploymentResolveResult> TryResolveDeploymentAsync(
        string org,
        string app,
        DeployEventRequest request,
        DeployEventType eventType
    )
    {
        bool isUninstallEvent = eventType is DeployEventType.UninstallSucceeded or DeployEventType.UninstallFailed;

        if (isUninstallEvent)
        {
            // Gateway currently gets the environment set to prod when in the production environment
            var environment = request.Environment.Equals("prod", StringComparison.OrdinalIgnoreCase)
                ? "production"
                : request.Environment;
            var deployment = await _deploymentRepository.GetPendingDecommission(org, app, environment);
            if (deployment == null)
            {
                return new DeploymentResolveResult(
                    null,
                    null,
                    NotFound($"No pending decommission deployment found for {org}/{app} in {environment}")
                );
            }

            return new DeploymentResolveResult(deployment, deployment.Build.Id, null);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.BuildId))
            {
                return new DeploymentResolveResult(
                    null,
                    null,
                    BadRequest("BuildId is required for non-uninstall events")
                );
            }

            var deployment = await _deploymentRepository.Get(org, request.BuildId);
            if (deployment == null)
            {
                return new DeploymentResolveResult(
                    null,
                    null,
                    NotFound($"Deployment with build ID {request.BuildId} not found")
                );
            }

            return new DeploymentResolveResult(deployment, request.BuildId, null);
        }
    }

    private static DeployEvent CreateDeployEvent(DeployEventType eventType, DeployEventRequest request)
    {
        return new DeployEvent
        {
            EventType = eventType,
            Message = request.Message,
            Timestamp = request.Timestamp,
            Origin = DeployEventOrigin.Webhook,
        };
    }

    private async Task PublishEntityUpdatedAsync(DeploymentEntity deployment)
    {
        await _entityUpdatedHubContext
            .Clients.Group(deployment.CreatedBy)
            .EntityUpdated(new EntityUpdated(EntityConstants.Deployment));
    }
}
