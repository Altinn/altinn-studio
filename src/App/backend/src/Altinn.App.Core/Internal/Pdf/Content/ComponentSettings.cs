using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

// The component settings that decide what a PDF shows, for the ones the backend's layout model does not have.

internal sealed record NumberFormatting
{
    public string? Currency { get; init; }

    public string? Unit { get; init; }

    /// <summary>Where the currency or unit is: "prefix" or "suffix".</summary>
    public string? Position { get; init; }

    public string? Align { get; init; }

    public NumberPattern? Number { get; init; }
}

/// <summary>The settings of the frontend's number format, react-number-format.</summary>
internal sealed record NumberPattern
{
    public Expression? ThousandSeparator { get; init; }

    public Expression? DecimalSeparator { get; init; }

    public Expression? Prefix { get; init; }

    public Expression? Suffix { get; init; }

    public int? DecimalScale { get; init; }

    public bool FixedDecimalScale { get; init; }

    /// <summary>A pattern with a # for each digit.</summary>
    public Expression? Format { get; init; }

    /// <summary>What a # is when there are no more digits.</summary>
    public string? Mask { get; init; }
}
