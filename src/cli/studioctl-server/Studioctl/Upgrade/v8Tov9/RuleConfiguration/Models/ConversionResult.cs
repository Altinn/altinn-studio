namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

/// <summary>Either a translated expression or the reason it needs a manual edit.</summary>
internal sealed record ConversionResult
{
    private ConversionResult() { }

    internal static ConversionResult Failed(ConditionalFailure failure) => new() { Failure = failure };

    internal static ConversionResult Converted(object? expression, bool inverted, bool requiresEnvironmentSettings) =>
        new()
        {
            Expression = expression,
            WasInverted = inverted,
            RequiresEnvironmentSettings = requiresEnvironmentSettings,
        };

    internal ConversionStatus Status => Failure is null ? ConversionStatus.Success : ConversionStatus.Failed;
    internal object? Expression { get; private init; }
    internal ConditionalFailure? Failure { get; private init; }
    internal bool WasInverted { get; private init; }
    internal bool RequiresEnvironmentSettings { get; private init; }
}

internal enum ConversionStatus
{
    Success,
    Failed,
}
