using System;
using Newtonsoft.Json.Linq;

namespace Altinn.Studio.Designer.Repository.Models;

public record AdminAuditLogEntry
{
    public long Id { get; init; }
    public required string Org { get; init; }
    public required string App { get; init; }

    /// <summary>The instance the action acted on; null for an action on many instances at once.</summary>
    public string? InstanceId { get; init; }

    /// <summary>The workflow an action on the workflow engine acted on; null for other actions.</summary>
    public Guid? WorkflowId { get; init; }
    public required string Action { get; init; }

    /// <summary>
    /// What an action on many instances was asked to do, as a JSON object; null for other actions.
    /// It is written with the entry and never changed. The admin API writes it out as that object,
    /// not as a string.
    /// </summary>
    public JRaw? Details { get; init; }

    /// <summary>
    /// What the workflow engine answered to an action on many instances, as a JSON object; null
    /// until it has answered, and for other actions.
    /// </summary>
    public JRaw? Outcome { get; init; }
    public required string Status { get; init; }
    public required string UserName { get; init; }
    public required string Env { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
}
