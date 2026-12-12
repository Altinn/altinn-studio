namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

/// <summary>
/// Result of attempting to convert a JavaScript rule function to an expression
/// </summary>
internal class ConversionResult
{
    /// <summary>
    /// Whether conversion was successful
    /// </summary>
    public ConversionStatus Status { get; set; }

    /// <summary>
    /// The generated expression as a nested array/object structure
    /// Will be serialized to JSON for output
    /// </summary>
    public object? Expression { get; set; }

    /// <summary>
    /// Primary reason for failure or reduced confidence
    /// </summary>
    public string? FailureReason { get; set; }

    /// <summary>
    /// Whether the expression was inverted due to "Show" action
    /// </summary>
    public bool WasInverted { get; set; }

    /// <summary>
    /// Whether the conversion requires environment settings to be added to the app
    /// This is set when window.location checks are converted to frontendSettings
    /// </summary>
    public bool RequiresEnvironmentSettings { get; set; }
}

internal enum ConversionStatus
{
    /// <summary>
    /// Successfully converted to expression
    /// </summary>
    Success,

    /// <summary>
    /// Could not convert automatically
    /// </summary>
    Failed,
}
