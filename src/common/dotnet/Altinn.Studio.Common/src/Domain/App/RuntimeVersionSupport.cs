using System;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A runtime version, and the versions of the Altinn.App libraries that implement it: from <see cref="From"/>, up to
/// but not including <see cref="Before"/>, by semantic version precedence.
/// </summary>
/// <remarks>
/// The contract file lists one for each runtime version. The ranges of two runtime versions may overlap, when a
/// release of the libraries implements both.
/// </remarks>
public sealed record RuntimeVersionSupport
{
    private RuntimeVersionSupport(RuntimeVersion version, SemanticVersion from, SemanticVersion before)
    {
        Version = version;
        From = from;
        Before = before;
    }

    /// <summary>The runtime version.</summary>
    public RuntimeVersion Version { get; }

    /// <summary>The first Altinn.App version that implements it.</summary>
    public SemanticVersion From { get; }

    /// <summary>The first Altinn.App version after the range.</summary>
    public SemanticVersion Before { get; }

    /// <summary>Creates the range, which has to hold at least one version.</summary>
    /// <exception cref="ArgumentException"><paramref name="from"/> does not come before <paramref name="before"/>.</exception>
    public static RuntimeVersionSupport Create(RuntimeVersion version, SemanticVersion from, SemanticVersion before)
    {
        if (!(from < before))
        {
            throw new ArgumentException(
                $"The Altinn.App versions of runtime version {version} start at {from.Value}, which is not before {before.Value}.",
                nameof(before)
            );
        }

        return new RuntimeVersionSupport(version, from, before);
    }

    /// <summary>Whether an Altinn.App version implements the runtime version.</summary>
    public bool IsImplementedBy(SemanticVersion altinnAppVersion) =>
        From <= altinnAppVersion && altinnAppVersion < Before;
}
