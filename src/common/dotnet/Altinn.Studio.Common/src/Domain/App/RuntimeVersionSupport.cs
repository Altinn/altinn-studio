using System;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A runtime version, and the versions of the forms app library from <see cref="From"/> up to <see cref="Before"/> that
/// implement it.
/// </summary>
/// <remarks>The contract's ranges do not overlap, so one version of the library implements at most one.</remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record RuntimeVersionSupport
{
    private RuntimeVersionSupport(RuntimeVersion version, SemanticVersion from, SemanticVersion before)
    {
        Version = version;
        From = from;
        Before = before;
        ExperimentalFrom = SemanticVersion.Parse($"{from.Major}.{from.Minor}.{from.Patch}-0");
    }

    /// <summary>The runtime version.</summary>
    public RuntimeVersion Version { get; }

    /// <summary>The first version of the library that implements it.</summary>
    public SemanticVersion From { get; }

    /// <summary>The first version of the library after the range.</summary>
    public SemanticVersion Before { get; }

    /// <summary>
    /// The first version of an experimental package that implements it: the first prerelease of <see cref="From"/>'s
    /// release, such as <c>9.0.0-0</c> for <c>9.0.0-rc.1</c>. A build of a pull request sorts just after the release
    /// it builds on, so one that builds on an earlier prerelease, such as <c>9.0.0-preview.17.pr.22471.g4918d52e</c>,
    /// comes before <see cref="From"/> yet carries the libraries being made for it.
    /// </summary>
    public SemanticVersion ExperimentalFrom { get; }

    // Creates the range, which has to hold at least one version.
    internal static RuntimeVersionSupport Create(RuntimeVersion version, SemanticVersion from, SemanticVersion before)
    {
        if (!(from < before))
        {
            throw new ArgumentException(
                $"The library versions of runtime version {version} start at {from.Value}, which is not before {before.Value}.",
                nameof(before)
            );
        }

        return new RuntimeVersionSupport(version, from, before);
    }

    // The first version of the library that implements the runtime version, for its experimental packages or not.
    internal SemanticVersion FromFor(FormsAppLibrary package) => package.IsExperimental ? ExperimentalFrom : From;

    // Whether a version of the library implements the runtime version. Only accepting a release decides that.
    internal bool IsImplementedBy(FormsAppLibrary package, SemanticVersion libraryVersion) =>
        FromFor(package) <= libraryVersion && libraryVersion < Before;
}
