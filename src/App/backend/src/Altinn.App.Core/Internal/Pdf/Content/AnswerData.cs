using System.Globalization;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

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

/// <param name="Options">What is chosen, without what the app's filter leaves out of several choices.</param>
/// <param name="IsSingle">Whether only one can be chosen.</param>
internal sealed record ChosenAnswer(IReadOnlyList<ChosenOption> Options, bool IsSingle) : AnswerData
{
    public override bool IsEmpty => Options.Count == 0;

    /// <summary>The form leaves out several choices without a label, but shows the value of a single one.</summary>
    public override string Text =>
        IsSingle
            ? string.Concat(Options.Select(option => option.Label ?? option.Value))
            // The form keeps the choices in a JavaScript object, which has whole numbers first
            : string.Join(
                ", ",
                Options.OrderBy(option => GetWholeNumber(option.Value)).Select(option => option.Label).OfType<string>()
            );

    /// <summary>The number that the text is written just like, or more than any when there is none.</summary>
    private static uint GetWholeNumber(string text) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint number)
        && number.ToString(CultureInfo.InvariantCulture) == text
            ? number
            : uint.MaxValue;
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

internal sealed record FilesAnswer(IReadOnlyList<DataElement> Files) : AnswerData
{
    public override bool IsEmpty => Files.Count == 0;

    public override string Text => string.Join(", ", Names);

    public IEnumerable<string?> Names => Files.Select(file => DisplayFormats.FileName(file.Filename));
}

/// <param name="Stored">What is stored of the place that the user has chosen.</param>
/// <param name="Drawings">What is drawn on the map.</param>
internal sealed record PlaceAnswer(string? Stored, IReadOnlyList<MapDrawing> Drawings) : AnswerData
{
    public override bool IsEmpty => Stored is null && Drawings.Count == 0;

    public override string Text => Stored?.Replace(",", ", ", StringComparison.Ordinal) ?? "";

    /// <summary>The place, or null when there is none or it cannot be read.</summary>
    public MapLocation? Location => Stored is null ? null : MapLocation.Parse(Stored);
}

/// <summary>A file that is sent through Altinn Broker, with how far it had come when the form was saved.</summary>
internal sealed record TransferAnswer(string? Id, string? Name, string? Status) : AnswerData
{
    public override bool IsEmpty => Id is null;

    public override string Text => IsSent ? DisplayFormats.FileName(Name ?? Id) ?? "" : "";

    /// <summary>Whether Altinn Broker has published the file to its receivers.</summary>
    public bool IsSent => Status is "Published" or "AllConfirmedDownloaded" or "Purged";
}

/// <param name="Rows">The value in each column, by its name.</param>
/// <param name="IsWholeList">Whether they are everything in the list, which the user has not been asked about.</param>
internal sealed record ListAnswer(IReadOnlyList<IReadOnlyDictionary<string, string?>> Rows, bool IsWholeList)
    : AnswerData
{
    public override bool IsEmpty => Rows.Count == 0 && !IsWholeList;

    public override string? Text => IsEmpty ? "" : null;
}

/// <param name="Entries">The entries of a subform.</param>
internal sealed record EntriesAnswer(IReadOnlyList<DataElementIdentifier> Entries) : AnswerData
{
    public override bool IsEmpty => Entries.Count == 0;

    public override string? Text => IsEmpty ? "" : null;
}
