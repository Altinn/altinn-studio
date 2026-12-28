using System.Text.Json.Serialization;
using Altinn.Studio.Cli.Upgrade;

namespace Altinn.Studio.StudioctlServer.Studioctl;

/// <summary>Status carries the wire spelling produced by <see cref="ToWire"/>.</summary>
internal sealed record UpgradeMessageResponse(
    string Text,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyList<UpgradeLocation>? Evidence = null
)
{
    internal static UpgradeMessageResponse From(Finding finding) =>
        new(
            finding.Message,
            ToWire(finding.Kind),
            finding.Evidence.Count == 0 ? null : finding.Evidence.Select(UpgradeLocation.From).ToArray()
        );

    private static string ToWire(FindingKind kind) =>
        kind switch
        {
            FindingKind.Failed => "FAIL",
            FindingKind.Manual => "TODO",
            FindingKind.Warning => "WARN",
            FindingKind.Changed or FindingKind.Checked => "OK",
            FindingKind.Unchanged => "SKIP",
            _ => "INFO",
        };
}

internal sealed record UpgradeLocation(
    string Path,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Line,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Symbol
)
{
    internal static UpgradeLocation From(Evidence at) =>
        new(at.Path.Value, at.Line > 0 ? at.Line : null, at.Symbol.Length > 0 ? at.Symbol : null);
}
