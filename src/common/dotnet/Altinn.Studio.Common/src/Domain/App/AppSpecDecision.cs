namespace Altinn.Studio.Common.Domain.App;

/// <summary>Whether the control plane accepts an app's <c>deployment/app.yaml</c>.</summary>
public abstract record AppSpecDecision
{
    private AppSpecDecision() { }

    /// <summary>The file is valid.</summary>
    /// <param name="Spec">The spec the file gives.</param>
    public sealed record Accepted(AppSpec Spec) : AppSpecDecision;

    /// <summary>The file is not valid.</summary>
    public sealed record Refused : AppSpecDecision
    {
        internal Refused(ValueList<AppSpecProblem> problems)
        {
            Problems = problems;
        }

        /// <summary>Each problem, in the order of the file. There is at least one.</summary>
        public ValueList<AppSpecProblem> Problems { get; }

        internal static Refused Of(AppSpecProblem problem) => new([problem]);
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
