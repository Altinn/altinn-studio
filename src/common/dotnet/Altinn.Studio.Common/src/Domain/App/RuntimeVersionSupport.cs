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
    }

    /// <summary>The runtime version.</summary>
    public RuntimeVersion Version { get; }

    /// <summary>The first version of the library that implements it.</summary>
    public SemanticVersion From { get; }

    /// <summary>The first version of the library after the range.</summary>
    public SemanticVersion Before { get; }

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

    // Whether a version of the library implements the runtime version. Only accepting a release decides that.
    internal bool IsImplementedBy(SemanticVersion libraryVersion) => From <= libraryVersion && libraryVersion < Before;
}
