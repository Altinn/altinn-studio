using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>What a finding means, however a client shows it.</summary>
internal enum FindingKind
{
    /// <summary>The upgrade changed something.</summary>
    Changed,

    /// <summary>The upgrade looked at something and it is as it should be.</summary>
    Checked,

    /// <summary>There was nothing to do, or what there was to do was not done.</summary>
    Unchanged,

    /// <summary>Worth knowing, and needs nothing done.</summary>
    Info,

    /// <summary>Worth looking at, and the upgrade is complete without it.</summary>
    Warning,

    /// <summary>A person has to do this before the app is upgraded.</summary>
    Manual,

    /// <summary>The upgrade could not do what it set out to do.</summary>
    Failed,
}

/// <summary>
/// One thing a migration or the engine changed, found or could not do. The code is stable and names it for tests and
/// tools, the message says it to a person, and the evidence says where in the app it is.
/// </summary>
internal sealed record Finding
{
    private Finding(string code, FindingKind kind, string message, ValueList<Evidence> evidence)
    {
        int dot = code.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == code.Length - 1)
            throw new ArgumentException("A code is a topic and what happened, separated by a dot.", nameof(code));
        Code = code;
        Kind = kind;
        Message = message;
        Evidence = evidence;
    }

    public string Code { get; }
    public FindingKind Kind { get; }
    public string Message { get; init; }
    public ValueList<Evidence> Evidence { get; }

    /// <summary>A change that succeeded but still needs review, such as a new authorization grant.</summary>
    public bool NeedsReview { get; private init; }

    public static Finding Changed(string code, string message, ValueList<Evidence> evidence = default) =>
        Changed(code, message, evidence, needsReview: false);

    public static Finding Changed(string code, string message, ValueList<Evidence> evidence, bool needsReview) =>
        new(code, FindingKind.Changed, message, evidence) { NeedsReview = needsReview };

    public static Finding Checked(string code, string message, ValueList<Evidence> evidence = default) =>
        new(code, FindingKind.Checked, message, evidence);

    public static Finding Unchanged(string code, string message, ValueList<Evidence> evidence = default) =>
        new(code, FindingKind.Unchanged, message, evidence);

    public static Finding Info(string code, string message, ValueList<Evidence> evidence = default) =>
        new(code, FindingKind.Info, message, evidence);

    public static Finding Warning(string code, string message, ValueList<Evidence> evidence = default) =>
        new(code, FindingKind.Warning, message, evidence);

    public static Finding Manual(string code, string message, ValueList<Evidence> evidence = default) =>
        new(code, FindingKind.Manual, message, evidence);

    public static Finding Failed(string code, string message, ValueList<Evidence> evidence = default) =>
        new(code, FindingKind.Failed, message, evidence);

    /// <summary>A file that could not be opened as the kind of file it is.</summary>
    public static Finding Unreadable(AppPath path, AppFileError error)
    {
        var (why, line) = error switch
        {
            AppFileError.NotUtf8 => ("it is not UTF-8", 0),
            AppFileError.NotJson { Position: var at } => (
                $"it is not JSON at line {at.Line}, column {at.Column}",
                at.Line
            ),
            AppFileError.NotXml { Position: var at } => (
                $"it is not XML at line {at.Line}, column {at.Column}",
                at.Line
            ),
            AppFileError.NotYaml { Position: var at } => (
                $"it is not YAML that can be read, at line {at.Line}, column {at.Column}",
                at.Line
            ),
            _ => ("it is not a JSON object", 0),
        };
        return Manual(
            "file.unreadable",
            $"Could not read {path}: {why}. Correct it and run the upgrade again.",
            [new Evidence(path, line)]
        );
    }

    /// <summary>A part of a file that could not be parsed.</summary>
    public static Finding Unreadable(AppPath path, AppFileProblem problem)
    {
        var what = problem.Kind switch
        {
            AppFileProblemKind.Missing => "is missing",
            AppFileProblemKind.Repeated => "is written more than once",
            _ => "has the wrong type",
        };
        return Manual(
            "file.unreadablePart",
            $"Could not read {problem.Path} in {path}: it {what}. Correct it and run the upgrade again.",
            [new Evidence(path, problem.Range.Start.Line, problem.Path)]
        );
    }
}

/// <summary>A place in the app. The line counts from one, and is zero for the file as a whole.</summary>
internal sealed record Evidence(AppPath Path, int Line = 0, string Symbol = "");
