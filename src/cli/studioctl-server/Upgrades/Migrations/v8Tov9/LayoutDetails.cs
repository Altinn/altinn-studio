using System.Text.Json;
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
