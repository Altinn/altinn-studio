using Altinn.App.Core.Internal.Texts;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>What a component holds, whatever it looks like where it is shown.</summary>
internal abstract record AnswerData
{
    /// <summary>Whether there is no answer.</summary>
    public abstract bool IsEmpty { get; }

    /// <summary>The answer as the form has it in one text, which conditions compare, or null when it has none.</summary>
    public abstract string? Text { get; }
}

/// <param name="Shown">What a PDF shows, or null when there is no answer.</param>
/// <param name="InForm">What the form shows, or null when that is the same.</param>
internal sealed record WrittenAnswer(string? Shown, string? InForm = null) : AnswerData
{
    public override bool IsEmpty => Shown is null;

    public override string Text => InForm ?? Shown ?? "";
}

/// <summary>An answer with several values, such as an address.</summary>
/// <param name="Parts">The parts that the user is asked for.</param>
/// <param name="Text">The values together.</param>
internal sealed record AnswerInParts(IReadOnlyList<AnswerPart> Parts, string Text) : AnswerData
{
    public override bool IsEmpty => Text.Length == 0;

    public override string Text { get; } = Text;

    /// <summary>The values together, without what a PDF hides.</summary>
    public string Shown { get; init; } = Text;
}

/// <param name="Binding">The name that the component binds the value to.</param>
/// <param name="Label">The label when the app has none of its own.</param>
/// <param name="Value">The value, or null when there is none.</param>
internal sealed record AnswerPart(string Binding, BackendTextResource Label, string? Value);
