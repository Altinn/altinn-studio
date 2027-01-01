namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// What is said of components: they are a PDF layout's own, or in a summary of answers that are given elsewhere.
/// </summary>
internal sealed record SummaryOptions
{
    /// <summary>For the components a PDF layout has itself.</summary>
    public static readonly SummaryOptions NotASummary = new();

    /// <summary>For the automatic PDF, which summarizes every page.</summary>
    public static readonly SummaryOptions Automatic = new() { IsSummary = true, IsAutomatic = true };

    public bool IsSummary { get; private init; }

    public bool IsAutomatic { get; private init; }
}
