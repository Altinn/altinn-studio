namespace Altinn.Studio.Common.Domain.App;

/// <summary>What kind of thing is wrong at a place in a file of an app.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum AppFileProblemKind
{
    /// <summary>Something required is not written, or is written as <c>null</c> or empty.</summary>
    Missing,

    /// <summary>What is written is not of the type that is read there.</summary>
    WrongType,

    /// <summary>It is written more than once, so that the file does not say which one is meant.</summary>
    Repeated,
}

/// <summary>
/// Why part of a file of an app could not be parsed, and where. A parser gives one in place of the value it could not
/// give. A host words it for its users.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppFileProblem
{
    internal AppFileProblem(AppFileProblemKind kind, string path, TextRange range)
    {
        Kind = kind;
        Path = path;
        Range = range;
    }

    /// <summary>What is wrong.</summary>
    public AppFileProblemKind Kind { get; }

    /// <summary>Where in the file, as a JSON pointer such as <c>/dataTypes/2/taskId</c>.</summary>
    public string Path { get; }

    /// <summary>Where in the file's text: what is wrong, or what lacks it when it is missing.</summary>
    public TextRange Range { get; }
}
