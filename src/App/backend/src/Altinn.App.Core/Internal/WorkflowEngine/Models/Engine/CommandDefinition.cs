using System.Text.Json;
using System.Text.Json.Serialization;

namespace Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;

/// <summary>
/// Describes a command to be executed by the workflow engine.
/// The engine stores and routes commands but does not interpret them —
/// the engine runs the registered command that matches <see cref="Type"/>.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CommandDefinition
{
    private static readonly JsonSerializerOptions _serializerOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// The command type discriminator. Matched against the engine's registered commands (e.g. "app", "webhook").
    /// </summary>
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    /// <summary>
    /// The maximum allowed execution time for the command.
    /// If the command does not complete within this time, it will be considered failed.
    /// </summary>
    [JsonPropertyName("maxExecutionTime")]
    public TimeSpan? MaxExecutionTime { get; init; }

    /// <summary>
    /// The step's total wait allowance: the maximum cumulative time it may spend parked in the engine's
    /// <c>Waiting</c> status across all deferrals, before the engine fails it. Not a poll interval — the
    /// command picks the delay before each re-check, and this caps the sum of them. Null falls back to
    /// the engine's own default (24h at the time of writing).
    /// </summary>
    [JsonPropertyName("waitBudget")]
    public TimeSpan? WaitBudget { get; init; }

    /// <summary>
    /// Command-specific data. The engine deserializes this into the type
    /// declared by the matching command.
    /// </summary>
    [JsonPropertyName("data")]
    public JsonElement? Data { get; init; }

    /// <summary>
    /// Creates a <see cref="CommandDefinition"/> with typed data serialized into <see cref="Data"/>.
    /// </summary>
    public static CommandDefinition Create<TData>(
        string type,
        TData data,
        TimeSpan? maxExecutionTime = null,
        TimeSpan? waitBudget = null
    )
        where TData : class =>
        new()
        {
            Type = type,
            MaxExecutionTime = maxExecutionTime,
            WaitBudget = waitBudget,
            Data = JsonSerializer.SerializeToElement(data, _serializerOptions),
        };

    /// <summary>
    /// Creates a <see cref="CommandDefinition"/> without data.
    /// </summary>
    public static CommandDefinition Create(
        string type,
        TimeSpan? maxExecutionTime = null,
        TimeSpan? waitBudget = null
    ) =>
        new()
        {
            Type = type,
            MaxExecutionTime = maxExecutionTime,
            WaitBudget = waitBudget,
        };

    /// <inheritdoc/>
    public override string ToString() => Type;
}
