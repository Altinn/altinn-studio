using System.Text.Json.Serialization;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades;

/// <summary>How a finding affects an upgrade, independent of how a client renders it.</summary>
internal enum UpgradeSeverity
{
    Info,
    Review,
    Manual,
    Error,
}

/// <summary>
/// One decision or outcome. Code and ActionId are stable across wording changes. A usage of an
/// affected API belongs to the evidence for this decision, rather than a warning in its own right.
/// </summary>
internal sealed record UpgradeFinding(
    string Code,
    string Topic,
    string ActionId,
    string Subject,
    UpgradeSeverity Severity,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Guidance,
    IReadOnlyList<UpgradeEvidence> Evidence
)
{
    /// <summary>The producing rule, shared with progress, steps and changed file owners.</summary>
    public string? RuleId { get; init; }

    /// <summary>Zero-based position in the rule's local messages for a message-backed action.</summary>
    public int? MessageIndex { get; init; }

    /// <summary>The outcome of a structured decision, independent of its diagnostic severity.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UpgradeDisposition? Disposition { get; init; }

    // Structured rules supply codes and typed evidence. The legacy title and guidance
    // remain for rules whose text still originates in the server.
    internal static UpgradeFinding Decision(
        string code,
        string topic,
        string actionId,
        UpgradeSeverity severity,
        UpgradeDisposition disposition,
        IReadOnlyList<UpgradeEvidence> evidence
    ) => new(code, topic, actionId, "", severity, null, null, evidence) { Disposition = disposition };
}

/// <summary>A repository-relative location. Line is one-based, or zero for a whole file.</summary>
internal sealed record UpgradeEvidence(string Path, int Line, string Symbol)
{
    public PdfLayoutLocation? Pdf { get; init; }
    public FileNameCorrection? FileName { get; init; }
    public ProcessTaskLocation? Task { get; init; }

    /// <summary>The declaration and corresponding v9 check, when the evidence is a task binding.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TaskBindingLocation? Binding { get; init; }

    /// <summary>The original layout set mapped to the affected task or UI folder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LayoutSetLocation? Layout { get; init; }

    /// <summary>Version selection constraints and, for a failed lookup, the affected package.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PackageTargetLocation? PackageTarget { get; init; }

    internal static UpgradeEvidence InApp(string relativePath, int line, string symbol) =>
        new(AppPaths.App + "/" + relativePath.Replace(System.IO.Path.DirectorySeparatorChar, '/'), line, symbol);
}

/// <summary>Whether this decision has been checked on a candidate. Publication is recorded separately.</summary>
internal enum UpgradeDisposition
{
    Verified,
    Advisory,
    Manual,
    Blocked,
    Failed,
}

/// <summary>
/// A declaration in the metadata's dataTypes array. Offsets are zero-based, half-open UTF-16 positions
/// in decoded text excluding the BOM. Only the effective declaration can carry an analyzer diagnostic.
/// </summary>
internal sealed record TaskBindingLocation(
    int DataTypeIndex,
    string? DataTypeId,
    string? TaskId,
    string? DiagnosticId,
    int Start,
    int End
)
{
    /// <summary>The existing taskIds list, including an explicit empty list, when the declaration is valid.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ValueList<string>? TaskIds { get; init; }
}

/// <summary>A source declaration in layout-sets.json. A subform may be inferred even when type is absent.</summary>
internal sealed record LayoutSetLocation(string LayoutSetId, string? DataType, string? Type);

/// <summary>
/// NuGet major and floor used for the app library pair. A failed package search also identifies
/// the package and exit code. Full tool output can include local paths or feed details.
/// </summary>
internal sealed record PackageTargetLocation(int MajorVersion, string MinimumVersion, string? PackageId, int? ExitCode)
{
    /// <summary>The resolved source pin, when it is known but cannot be edited in place.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceVersion { get; init; }
}

internal sealed record PdfLayoutLocation(string TaskId, string LayoutName);

internal sealed record FileNameCorrection(string ExpectedName, bool IsFolder);

internal sealed record ProcessTaskLocation(string? Id, string Type);
