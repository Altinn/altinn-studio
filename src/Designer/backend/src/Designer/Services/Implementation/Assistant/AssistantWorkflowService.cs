using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Evaluators;
using Altinn.Studio.Designer.Hubs.EntityUpdate;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.ApiKey;
using Altinn.Studio.Designer.Models.Assistant;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Assistant;
using Altinn.Studio.Designer.Services.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Designer.Services.Implementation.Assistant;

internal sealed class AssistantWorkflowService(
    IChatService chatService,
    ICanUseAiAssistantEvaluator canUseAiAssistantEvaluator,
    IAssistantWebSocketService webSocketService,
    IApiKeyService apiKeyService,
    IAssistantServiceClient assistantClient,
    IAssistantWorkingCopy workingCopy,
    IHubContext<EntityUpdatedHub, IEntityUpdateClient> entityUpdatedHubContext,
    TimeProvider timeProvider,
    ILogger<AssistantWorkflowService> logger
) : IAssistantWorkflowService
{
    private static readonly TimeSpan s_apiKeyLifetime = TimeSpan.FromMinutes(20);

    public async Task<AssistantWorkflowStatus> StartWorkflow(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        StartAssistantWorkflowRequest request,
        CancellationToken cancellationToken
    )
    {
        SessionAccess access = await OpenSession(
            editingContext,
            threadId,
            registrationRequired: true,
            cancellationToken
        );
        if (!access.IsGranted)
        {
            return access.Status;
        }

        AssistantWorkingCopyFiles? files = workingCopy.ReadFiles(editingContext);
        if (files is null)
        {
            return AssistantWorkflowStatus.AppTooLarge;
        }

        IReadOnlyList<AssistantWorkflowAttachment> attachments = await ReadAttachments(
            request.Attachments,
            cancellationToken
        );
        string apiKey = await CreateApiKey(editingContext.Developer, cancellationToken);

        logger.LogInformation(
            "Starting Assistant workflow for user: {Developer}, session: {SessionId}",
            editingContext.Developer,
            threadId
        );
        await assistantClient.StartWorkflow(
            new AssistantWorkflowStartRequest(
                SessionId: threadId.ToString(),
                Goal: request.Goal,
                Org: editingContext.Org,
                App: editingContext.Repo,
                Files: files.Files,
                Branch: files.Branch,
                AllowAppChanges: request.AllowAppChanges,
                CostOrg: access.CostOrg,
                Attachments: attachments
            ),
            editingContext.Developer,
            apiKey,
            cancellationToken
        );
        return AssistantWorkflowStatus.Success;
    }

    public async Task<AssistantWorkflowStatus> CancelWorkflow(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        CancellationToken cancellationToken
    )
    {
        SessionAccess access = await OpenSession(
            editingContext,
            threadId,
            registrationRequired: false,
            cancellationToken
        );
        if (!access.IsGranted)
        {
            return access.Status;
        }

        await assistantClient.CancelWorkflow(editingContext.Developer, threadId.ToString(), cancellationToken);

        logger.LogInformation("Session {SessionId} cancelled by {Developer}", threadId, editingContext.Developer);
        return AssistantWorkflowStatus.Success;
    }

    public async Task<AssistantWorkflowStatus> RespondToPermission(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        string requestId,
        bool granted,
        CancellationToken cancellationToken
    )
    {
        SessionAccess access = await OpenSession(
            editingContext,
            threadId,
            registrationRequired: false,
            cancellationToken
        );
        if (!access.IsGranted)
        {
            return access.Status;
        }

        await assistantClient.RespondToPermission(
            editingContext.Developer,
            threadId.ToString(),
            requestId,
            granted,
            cancellationToken
        );

        logger.LogInformation(
            "Permission request in session {SessionId} answered by {Developer}: granted={Granted}",
            threadId,
            editingContext.Developer,
            granted
        );
        return AssistantWorkflowStatus.Success;
    }

    public async Task<AssistantChangesResult> ApplyChanges(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        ApplyAssistantChangesRequest request,
        CancellationToken cancellationToken
    )
    {
        SessionAccess access = await CheckAccess(editingContext, threadId, cancellationToken);
        if (!access.IsGranted)
        {
            return new AssistantChangesResult(access.Status, null);
        }

        AssistantChangeSetOutcome outcome;
        try
        {
            outcome = await workingCopy.Apply(editingContext, request.Branch, request.Changes, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            // The file APIs refuse a path outside the repository, in its git folder or through a link.
            logger.LogWarning(ex, "Refused the changes of session {SessionId}", threadId);
            return new AssistantChangesResult(AssistantWorkflowStatus.InvalidChanges, null);
        }

        logger.LogInformation(
            "Changes of session {SessionId} for {Developer}: {Outcome}",
            threadId,
            editingContext.Developer,
            outcome.GetType().Name
        );
        if (outcome is not AssistantChangeSetOutcome.Applied)
        {
            return new AssistantChangesResult(AssistantWorkflowStatus.Success, new([], Notice(outcome)));
        }

        await NotifyAppTabs(editingContext);
        return new AssistantChangesResult(
            AssistantWorkflowStatus.Success,
            new([.. request.Changes.Select(change => change.Path)], null)
        );
    }

    // The assistant service sends the developer's events on the connection that registered a session last. After a
    // restart of the assistant service or of the replica that had that connection, no connection gets the events
    // until a command registers a session again.
    private async Task<SessionAccess> OpenSession(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        bool registrationRequired,
        CancellationToken cancellationToken
    )
    {
        SessionAccess access = await CheckAccess(editingContext, threadId, cancellationToken);
        if (!access.IsGranted)
        {
            return access;
        }

        try
        {
            await webSocketService.RegisterSessionAsync(
                threadId.ToString(),
                editingContext.Developer,
                cancellationToken
            );
        }
        catch (Exception ex) when (!registrationRequired && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                ex,
                "Could not register session {SessionId} for {Developer}. The command is sent anyway.",
                threadId,
                editingContext.Developer
            );
        }

        return access;
    }

    private async Task<SessionAccess> CheckAccess(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        CancellationToken cancellationToken
    )
    {
        string? costOrg = await canUseAiAssistantEvaluator.ResolveCostOrg(editingContext.Org, editingContext.Repo);
        if (costOrg is null)
        {
            logger.LogWarning(
                "User {Developer} was denied assistant access for org {Org}",
                editingContext.Developer,
                editingContext.Org
            );
            return SessionAccess.Refused(AssistantWorkflowStatus.Forbidden);
        }

        if (!await chatService.ThreadBelongsToDeveloperAsync(threadId, editingContext, cancellationToken))
        {
            return SessionAccess.Refused(AssistantWorkflowStatus.NotFound);
        }

        return SessionAccess.Granted(costOrg);
    }

    /// <summary>
    /// Tells each tab of the developer to read the app again, so the editors and the count of changes to share show
    /// the assistant's changes.
    /// </summary>
    private async Task NotifyAppTabs(AltinnRepoEditingContext editingContext)
    {
        try
        {
            await entityUpdatedHubContext
                .Clients.Group(editingContext.Developer)
                .EntityUpdated(new EntityUpdated(EntityConstants.AppFiles, editingContext.Org, editingContext.Repo));
        }
        catch (Exception ex)
        {
            // The changes are in the working copy, so the answer must not say otherwise.
            logger.LogError(
                ex,
                "Failed to tell the tabs of {Developer} that the app changed",
                editingContext.Developer
            );
        }
    }

    private static string? Notice(AssistantChangeSetOutcome outcome) =>
        outcome switch
        {
            AssistantChangeSetOutcome.BranchChanged =>
                "Jeg la ikke inn endringene i appen, fordi du byttet gren mens jeg jobbet.",
            AssistantChangeSetOutcome.Conflict conflict =>
                $"Jeg la ikke inn endringene i appen, fordi du endret {NorwegianList(conflict.Files)} "
                    + "mens jeg jobbet. Be meg om endringene igjen hvis du fortsatt vil ha dem.",
            _ => null,
        };

    private static string NorwegianList(IReadOnlyList<string> paths)
    {
        string[] items = [.. paths.Select(path => $"`{path}`")];
        return items.Length < 2 ? string.Concat(items) : $"{string.Join(", ", items[..^1])} og {items[^1]}";
    }

    private static async Task<IReadOnlyList<AssistantWorkflowAttachment>> ReadAttachments(
        IReadOnlyList<IFormFile> files,
        CancellationToken cancellationToken
    )
    {
        var attachments = new List<AssistantWorkflowAttachment>(files.Count);
        foreach (IFormFile file in files)
        {
            byte[] content = new byte[file.Length];
            await using (Stream stream = file.OpenReadStream())
            {
                await stream.ReadExactlyAsync(content, cancellationToken);
            }

            attachments.Add(new AssistantWorkflowAttachment(file.FileName, file.ContentType, file.Length, content));
        }

        return attachments;
    }

    private async Task<string> CreateApiKey(string developer, CancellationToken cancellationToken)
    {
        var (rawKey, _) = await apiKeyService.CreateAsync(
            developer,
            $"assistant-{Guid.NewGuid()}",
            ApiKeyType.System,
            timeProvider.GetUtcNow().Add(s_apiKeyLifetime),
            cancellationToken: cancellationToken
        );
        return rawKey;
    }

    private sealed class SessionAccess
    {
        private SessionAccess(AssistantWorkflowStatus status, string? costOrg)
        {
            Status = status;
            CostOrg = costOrg;
        }

        public AssistantWorkflowStatus Status { get; }

        public string? CostOrg { get; }

        [MemberNotNullWhen(true, nameof(CostOrg))]
        public bool IsGranted => CostOrg is not null;

        public static SessionAccess Granted(string costOrg) => new(AssistantWorkflowStatus.Success, costOrg);

        public static SessionAccess Refused(AssistantWorkflowStatus status) =>
            status == AssistantWorkflowStatus.Success
                ? throw new ArgumentOutOfRangeException(nameof(status), status, "A refusal needs a refused status.")
                : new(status, null);
    }
}
