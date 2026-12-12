namespace Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;

/// <summary>
/// Response from the workflow engine abandon endpoint.
/// </summary>
internal sealed record AbandonWorkflowResponse(Guid WorkflowId, DateTimeOffset AbandonedAt);
