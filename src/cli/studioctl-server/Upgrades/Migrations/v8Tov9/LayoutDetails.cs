using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>JSON diagnostics are local to the run and may quote data from the application.</summary>
internal sealed record LayoutJsonFailure(string Diagnostic, long? BytePosition) : UpgradeDetail
{
    internal static LayoutJsonFailure From(JsonException exception) =>
        new(exception.Message, exception.BytePositionInLine);

    internal static UpgradeEvidence Site(string path, JsonException exception) =>
        UpgradeEvidence.File(path, exception.LineNumber is { } line ? checked((int)line + 1) : 0);
}

/// <summary>Keep all overrides for one file together. The original values are for the local response only.</summary>
internal sealed record RequiredLabelOverrides(string Key, ValueList<string?> Values) : UpgradeDetail;

internal enum CalculationListIssue
{
    NotObject,
    NullCalculations,
    InvalidType,
    DuplicateCalculations,
    InvalidCalculation,
    EmptyFieldName,
    MissingExpression,
    ConflictingField,
}

internal sealed record CalculationListProblem(CalculationListIssue Issue, string? Field = null);

internal sealed record CalculationListProblems(ValueList<CalculationListProblem> Items) : UpgradeDetail;

internal sealed record LayoutComponent(string Path, string Type, string? Id)
{
    internal static LayoutComponent From(string path, string type, JsonObject component) =>
        new(path, type, component["id"] is JsonValue id && id.TryGetValue<string>(out var text) ? text : null);
}

internal sealed record BindingConflict(string OldName, string NewName, string? ComponentType = null) : UpgradeDetail
{
    internal UpgradeFinding Finding(string path) =>
        UpgradeFinding.Manual(
            "layouts.bindingConflict",
            this,
            path,
            [UpgradeEvidence.File(path, symbol: OldName), UpgradeEvidence.File(path, symbol: NewName)]
        );
}

internal sealed record SaveDelay(int Milliseconds, ValueList<LayoutComponent> Components) : UpgradeDetail;

internal sealed record LayoutRequirement(LayoutComponent Component, RequirementConflict Conflict) : UpgradeDetail;

internal abstract record RequirementConflict(string Property)
{
    internal sealed record Expression(string Property) : RequirementConflict(Property);

    internal sealed record InvalidMinimum(string Property) : RequirementConflict(Property);

    internal sealed record UnresolvedSubform(string Property) : RequirementConflict(Property);

    internal sealed record Mismatch(string Property, bool Required, int Minimum, bool Defaulted, string? DataType)
        : RequirementConflict(Property);
}

internal sealed record MarkersRemoved(int Count) : UpgradeDetail;

internal sealed record LegacyRulesRetired(int Configurations, int Handlers) : UpgradeDetail;

internal sealed record RetainedLayoutSets(ValueList<string> Names) : UpgradeDetail;

internal sealed record LayoutFolderSummary(
    int Migrated,
    int Renamed,
    int Copied,
    int DeletedSources,
    bool GlobalSettings
);

internal sealed record LayoutFolders(ValueList<LayoutPageTransfer> Transfers, LayoutFolderSummary? Completed)
    : LayoutPageChanges(Transfers);
