using System;
using System.Text;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Reads an <see cref="AppSpec"/> from <c>deployment/app.yaml</c>.</summary>
/// <remarks>
/// The file is YAML 1.2, so <c>yes</c> is a string, as it is for Go's YAML parser and unlike in YAML 1.1. It refuses
/// anchors, aliases and tags, which no setting needs.
/// </remarks>
public sealed class AppSpecReader : IAppSourceReader
{
    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private AppSpecReading? _reading;

    /// <inheritdoc />
    public bool Accepts(AppFilePath path) => string.Equals(path.Value, AppSpec.FilePath, StringComparison.Ordinal);

    /// <inheritdoc />
    public void Read(AppFilePath path, ReadOnlyMemory<byte> content)
    {
        string text;
        try
        {
            text = _utf8.GetString(content.ToArray());
        }
        catch (DecoderFallbackException)
        {
            _reading = AppSpecReading.Invalid.Of(
                new AppSpecProblem("/", AppSpecProblemKind.Syntax, "The file is not UTF-8.")
            );
            return;
        }

        Read(path, text);
    }

    /// <inheritdoc />
    public void Read(AppFilePath path, string content)
    {
        if (Accepts(path))
        {
            _reading = AppSpecParser.Parse(content);
        }
    }

    /// <summary>What the file says, or <see cref="AppSpecReading.Absent"/> when the app has none.</summary>
    public AppSpecReading Build() => _reading ?? new AppSpecReading.Absent();
}

/// <summary>What reading <c>deployment/app.yaml</c> gives.</summary>
public abstract record AppSpecReading
{
    private AppSpecReading() { }

    /// <summary>The app has no <c>deployment/app.yaml</c>.</summary>
    public sealed record Absent : AppSpecReading;

    /// <summary>The file is valid.</summary>
    /// <param name="Spec">What it says.</param>
    public sealed record Read(AppSpec Spec) : AppSpecReading;

    /// <summary>The file is not valid.</summary>
    public sealed record Invalid : AppSpecReading
    {
        internal Invalid(ValueList<AppSpecProblem> problems)
        {
            Problems = problems;
        }

        /// <summary>Each problem, in the order of the file. There is at least one.</summary>
        public ValueList<AppSpecProblem> Problems { get; }

        internal static Invalid Of(AppSpecProblem problem) => new([problem]);
    }
}

/// <summary>Something that makes <c>deployment/app.yaml</c> invalid.</summary>
/// <param name="Path">Where in the file, as a JSON pointer such as <c>/spec/scaling</c>.</param>
/// <param name="Kind">What kind of problem it is.</param>
/// <param name="Message">What is wrong, for the app developer.</param>
public sealed record AppSpecProblem(string Path, AppSpecProblemKind Kind, string Message)
{
    /// <summary>Returns the path and the message.</summary>
    public override string ToString() => $"{Path}: {Message}";
}

/// <summary>What kind of problem makes <c>deployment/app.yaml</c> invalid.</summary>
public enum AppSpecProblemKind
{
    /// <summary>The file is not YAML this reader reads, such as one with a key twice, an alias or a tag.</summary>
    Syntax,

    /// <summary>The file has no YAML document.</summary>
    Empty,

    /// <summary>The file has more than one YAML document.</summary>
    SeveralDocuments,

    /// <summary>A value is of the wrong type, such as a string where a number goes.</summary>
    WrongType,

    /// <summary>A field the file cannot have.</summary>
    UnknownField,

    /// <summary>A field the file has to have.</summary>
    MissingField,

    /// <summary>A value of the right type that the field does not allow.</summary>
    InvalidValue,

    /// <summary>A choice, such as <c>fixed</c> or <c>autoscaling</c>, that sets none or more than one.</summary>
    NotOneVariant,

    /// <summary>Autoscaling's <c>min</c> is more than its <c>max</c>.</summary>
    MinAboveMax,

    /// <summary>A request is more than the limit of the same resource.</summary>
    RequestsAboveLimits,

    /// <summary>A list has a name twice.</summary>
    DuplicateName,
}
