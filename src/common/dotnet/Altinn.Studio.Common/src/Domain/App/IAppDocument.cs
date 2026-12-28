namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A file of an app as it is written: its text, what kept it from finding its parts, and a way to change it. It is
/// what a host needs to open a file of any kind and to collect what was changed in it, without knowing the kind.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
interface IAppDocument
{
    /// <summary>The text of the file.</summary>
    TextContent Content { get; }

    /// <summary>What kept the document from finding its parts. Empty when it found them all.</summary>
    ValueList<AppFileProblem> Problems { get; }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    AppFileEdit Edit();
}
