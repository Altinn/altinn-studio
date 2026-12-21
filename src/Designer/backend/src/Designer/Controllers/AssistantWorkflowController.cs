using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Filters;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.ApiKeyAuth;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces.Assistant;
using Altinn.Studio.Designer.Services.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Studio.Designer.Controllers;

/// <summary>
/// The browser sends its commands for the assistant workflow in a thread to this controller, and the assistant
/// service sends the change set of each answer. The browser gets the events of the workflow through
/// <see cref="Hubs.Assistant.AssistantProxyHub"/>.
/// <para>
/// The assistant service calls with the API key that Designer made for the run, so only the endpoint for the change
/// set allows API keys. The key must not start or steer runs.
/// </para>
/// </summary>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route(
    "designer/api/{org}/{app:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/assistant/threads/{threadId:guid}"
)]
public sealed class AssistantWorkflowController(IAssistantWorkflowService workflowService) : ControllerBase
{
    // The load balancer rejects larger request bodies.
    private const long MaxRequestBytes = 50 * 1024 * 1024;
    private const long MaxAttachmentBytes = 20 * 1024 * 1024;

    private static readonly HashSet<string> s_allowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf",
        ".md",
        ".txt",
        ".png",
        ".jpg",
        ".jpeg",
        ".gif",
        ".webp",
    };

    /// <summary>
    /// Sends the developer's message and its attachments to the assistant.
    /// The assistant starts a workflow in the thread.
    /// </summary>
    [HttpPost("workflow")]
    [RequestSizeLimit(MaxRequestBytes)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> StartWorkflow(
        string org,
        string app,
        Guid threadId,
        [FromForm] StartAssistantWorkflowRequest request,
        CancellationToken cancellationToken
    )
    {
        string? attachmentError = ValidateAttachments(request.Attachments);
        if (attachmentError is not null)
        {
            return BadRequest(attachmentError);
        }

        AssistantWorkflowStatus status = await workflowService.StartWorkflow(
            GetEditingContext(org, app),
            threadId,
            request,
            cancellationToken
        );
        return ToActionResult(status);
    }

    /// <summary>
    /// Cancels the workflow that runs in the thread.
    /// </summary>
    [HttpPost("workflow/cancel")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CancelWorkflow(
        string org,
        string app,
        Guid threadId,
        CancellationToken cancellationToken
    )
    {
        AssistantWorkflowStatus status = await workflowService.CancelWorkflow(
            GetEditingContext(org, app),
            threadId,
            cancellationToken
        );
        return ToActionResult(status);
    }

    /// <summary>
    /// Sends the developer's answer to a permission request from the workflow in the thread.
    /// </summary>
    [HttpPost("workflow/permission")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RespondToPermission(
        string org,
        string app,
        Guid threadId,
        [FromBody] AssistantPermissionResponseRequest request,
        CancellationToken cancellationToken
    )
    {
        AssistantWorkflowStatus status = await workflowService.RespondToPermission(
            GetEditingContext(org, app),
            threadId,
            request.RequestId,
            request.Granted,
            cancellationToken
        );
        return ToActionResult(status);
    }

    /// <summary>
    /// Writes the change set of an answer in the thread into the developer's working copy. The assistant service
    /// calls this endpoint when a run ends, and calls it again if it gets no answer. A second call finds the changes
    /// already written.
    /// </summary>
    /// <returns>What Designer did with the change set. A change set that Designer did not write, because the
    /// developer changed the files or the branch, also gets 200.</returns>
    [HttpPost("changes")]
    [AllowApiKey]
    [IgnoreAntiforgeryToken]
    [TypeFilter(typeof(ConditionalAntiforgeryFilter))]
    [UseSystemTextJson]
    [RequestSizeLimit(MaxRequestBytes)]
    [ProducesResponseType(typeof(AssistantChangesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ApplyChanges(
        string org,
        string app,
        Guid threadId,
        [FromBody] ApplyAssistantChangesRequest request,
        CancellationToken cancellationToken
    )
    {
        AssistantChangesResult result = await workflowService.ApplyChanges(
            GetEditingContext(org, app),
            threadId,
            request,
            cancellationToken
        );
        return result switch
        {
            AssistantChangesResult.Taken taken => Ok(taken.Response),
            AssistantChangesResult.Refused refused => ToActionResult(refused.Status),
            _ => throw new UnreachableException(),
        };
    }

    private static string? ValidateAttachments(IReadOnlyList<IFormFile> files)
    {
        foreach (IFormFile file in files)
        {
            if (file.Length == 0)
            {
                return $"The file '{file.FileName}' is empty.";
            }

            if (file.Length > MaxAttachmentBytes)
            {
                return $"The file '{file.FileName}' exceeds the {MaxAttachmentBytes / 1024 / 1024} MB limit.";
            }

            string extension = Path.GetExtension(file.FileName);
            if (!s_allowedExtensions.Contains(extension))
            {
                return $"File type '{extension}' is not allowed.";
            }
        }

        return null;
    }

    private IActionResult ToActionResult(AssistantWorkflowStatus status) =>
        status switch
        {
            AssistantWorkflowStatus.Success => NoContent(),
            AssistantWorkflowStatus.Forbidden => StatusCode(StatusCodes.Status403Forbidden),
            AssistantWorkflowStatus.NotFound => NotFound(),
            AssistantWorkflowStatus.AppTooLarge => StatusCode(StatusCodes.Status413PayloadTooLarge),
            AssistantWorkflowStatus.InvalidChanges => BadRequest(),
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };

    private AltinnRepoEditingContext GetEditingContext(string org, string app)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        return AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
    }
}
