using System.Text.Json.Serialization;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Typed facts for a particular decision. The host can translate them to the public response.
/// A persisted report must explicitly select safe fields. Local diagnostics can include app data.
/// </summary>
internal abstract record UpgradeDetail
{
    private protected UpgradeDetail() { }
}

/// <summary>Local absolute path of an input rejected before it could be read.</summary>
internal sealed record CheckoutLocation(string Path) : UpgradeDetail;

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
    internal UpgradeDetail? Detail { get; init; }

    internal T RequireDetail<T>()
        where T : UpgradeDetail =>
        Detail as T ?? throw new InvalidDataException($"Expected {typeof(T).Name} for {Code}.");

    // A blocked proposal can still require a manual decision. Keep severity and
    // disposition independent and use this same test in the engine and the corpus.
    internal bool RequiresManualWork => Severity == UpgradeSeverity.Manual || Disposition == UpgradeDisposition.Manual;
    internal bool IsFailure => Severity == UpgradeSeverity.Error || Disposition == UpgradeDisposition.Failed;

    /// <summary>The producing rule, shared with progress, steps and changed file owners.</summary>
    public string? RuleId { get; init; }

    /// <summary>Identifies a distinct check sharing the rule's verified edit batch.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartId { get; init; }

    /// <summary>Zero-based position in the rule's local messages for a message-backed action.</summary>
    public int? MessageIndex { get; init; }

    /// <summary>The outcome of a structured decision, independent of its diagnostic severity.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UpgradeDisposition? Disposition { get; init; }

    internal static UpgradeFinding Decision(
        string code,
        string topic,
        string actionId,
        UpgradeSeverity severity,
        UpgradeDisposition disposition,
        IReadOnlyList<UpgradeEvidence> evidence
    ) => new(code, topic, actionId, "", severity, null, null, evidence) { Disposition = disposition };

    internal static UpgradeFinding Manual(
        string code,
        UpgradeDetail? detail = null,
        string subject = "",
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeSeverity.Manual, UpgradeDisposition.Manual, detail, subject, evidence);

    /// <summary>A manual review of an edit that consumes the evidence that prompted it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReviewsChange { get; init; }

    internal static UpgradeFinding ReviewChange(
        string code,
        UpgradeDetail? detail = null,
        string subject = "",
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Manual(code, detail, subject, evidence) with { ReviewsChange = true };

    internal static UpgradeFinding Review(
        string code,
        UpgradeDetail? detail = null,
        string subject = "",
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeSeverity.Review, UpgradeDisposition.Advisory, detail, subject, evidence);

    internal static UpgradeFinding Info(
        string code,
        UpgradeDetail? detail = null,
        string subject = "",
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeSeverity.Info, UpgradeDisposition.Information, detail, subject, evidence);

    internal static UpgradeFinding Changed(
        string code,
        UpgradeDetail? detail = null,
        string subject = "",
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeSeverity.Info, UpgradeDisposition.Verified, detail, subject, evidence);

    internal static UpgradeFinding Checked(
        string code,
        UpgradeDetail? detail = null,
        string subject = "",
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeSeverity.Info, UpgradeDisposition.Checked, detail, subject, evidence);

    internal static UpgradeFinding Skip(
        string code,
        UpgradeDetail? detail = null,
        string subject = "",
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeSeverity.Info, UpgradeDisposition.Unchanged, detail, subject, evidence);

    internal static UpgradeFinding Failed(
        string code,
        UpgradeDetail? detail = null,
        string subject = "",
        IReadOnlyList<UpgradeEvidence>? evidence = null
    ) => Create(code, UpgradeSeverity.Error, UpgradeDisposition.Failed, detail, subject, evidence);

    private static UpgradeFinding Create(
        string code,
        UpgradeSeverity severity,
        UpgradeDisposition disposition,
        UpgradeDetail? detail,
        string subject,
        IReadOnlyList<UpgradeEvidence>? evidence
    )
    {
        var separator = code.IndexOf('.');
        if (separator <= 0 || separator == code.Length - 1)
            throw new ArgumentException("Expected a topic and action, separated by a dot.", nameof(code));
        return Decision(code, code[..separator], code[(separator + 1)..], severity, disposition, evidence ?? []) with
        {
            Subject = subject,
            Detail = detail,
        };
    }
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

    internal static string Relative(string root, string file) =>
        System.IO.Path.GetRelativePath(root, file).Replace(System.IO.Path.DirectorySeparatorChar, '/');

    internal static UpgradeEvidence File(string path, int line = 0, string symbol = "") =>
        new(path.Replace(System.IO.Path.DirectorySeparatorChar, '/'), line, symbol);

    internal static UpgradeEvidence InApp(string relativePath, int line, string symbol) =>
        new(AppPaths.App + "/" + relativePath.Replace(System.IO.Path.DirectorySeparatorChar, '/'), line, symbol);
}

/// <summary>Whether this decision has been checked on a candidate. Publication is recorded separately.</summary>
internal enum UpgradeDisposition
{
    Verified,
    Checked,
    Unchanged,
    Information,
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
