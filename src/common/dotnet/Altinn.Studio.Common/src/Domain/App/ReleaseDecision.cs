using System;
using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Whether the control plane accepts a release of an app, and what an accepted release is.</summary>
public abstract record ReleaseDecision
{
    private ReleaseDecision() { }

    /// <summary>
    /// Accepts a release from its files, or refuses it. It refuses a <c>deployment/app.yaml</c> with problems first,
    /// then a release whose runtime version is unclear.
    /// </summary>
    /// <param name="files">The release's files.</param>
    /// <param name="contract">The contract, with the runtime versions this build knows.</param>
    public static ReleaseDecision Accept(ReleaseFiles files, AppContract contract)
    {
        AppSpec? spec = null;
        switch (files.Spec)
        {
            case AppSpecDecision.Refused refused:
                return new RefusedSpec(refused.Problems);
            case AppSpecDecision.Accepted accepted:
                spec = accepted.Spec;
                break;
        }

        AppDescription app = files.Description();
        SemanticVersion? library = LibraryVersion(app);
        return RuntimeVersionDecision.Decide(app, spec, contract) switch
        {
            RuntimeVersionDecision.Stopped stopped => new RefusedRuntimeVersion(stopped.Reason, stopped.Message),
            RuntimeVersionDecision.Decided decided => new Accepted(
                new AcceptedRelease.OnRuntimeVersion(
                    contract.ImageLabels,
                    decided.Version,
                    spec ?? AppSpec.Default,
                    library
                )
            ),
            _ => new Accepted(new AcceptedRelease.Legacy(contract.ImageLabels, library)),
        };
    }

    // A floating version says nothing about what the image holds.
    private static SemanticVersion? LibraryVersion(AppDescription app) =>
        app switch
        {
            AppDescription.FormsApp.V8OrEarlier { Library.SemanticVersion: { } version } => version,
            AppDescription.FormsApp.V9OrLater { Library.SemanticVersion: { } version } => version,
            AppDescription.FormsApp.Inconsistent { Library.SemanticVersion: { } version } => version,
            _ => null,
        };

    /// <summary>The release is accepted.</summary>
    /// <param name="Release">What was accepted.</param>
    public sealed record Accepted(AcceptedRelease Release) : ReleaseDecision;

    /// <summary>The release is refused, since its <c>deployment/app.yaml</c> is not valid.</summary>
    /// <param name="Problems">Each problem, in the order of the file.</param>
    public sealed record RefusedSpec(ValueList<AppSpecProblem> Problems) : ReleaseDecision;

    /// <summary>The release is refused, since its runtime version is not clear.</summary>
    /// <param name="Reason">Why.</param>
    /// <param name="Message">What is wrong, and what the app developer can do.</param>
    public sealed record RefusedRuntimeVersion(RuntimeVersionStopReason Reason, string Message) : ReleaseDecision;
}

/// <summary>A release the control plane accepted: a legacy release, or a release on a runtime version.</summary>
public abstract record AcceptedRelease
{
    private readonly ImageLabels _labels;

    private AcceptedRelease(ImageLabels labels, SemanticVersion? libraryVersion)
    {
        _labels = labels;
        LibraryVersion = libraryVersion;
    }

    /// <summary>The exact version of the forms app library, for a forms app that references one.</summary>
    public SemanticVersion? LibraryVersion { get; }

    /// <summary>
    /// The record of the release: the labels the build writes on its image, by the contract's names for them.
    /// </summary>
    public IReadOnlyDictionary<string, string> Record()
    {
        var labels = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (LibraryVersion is not null)
        {
            labels.Add(_labels.FormsAppLibraryVersion, LibraryVersion.Value);
        }

        if (this is OnRuntimeVersion release)
        {
            labels.Add(_labels.RuntimeVersion, release.RuntimeVersion.ToString());
            labels.Add(_labels.AppSpec, release.Spec.Record());
        }

        return labels;
    }

    /// <summary>A release with the setup v8 apps have, which has no runtime version and no app spec.</summary>
    public sealed record Legacy : AcceptedRelease
    {
        internal Legacy(ImageLabels labels, SemanticVersion? libraryVersion)
            : base(labels, libraryVersion) { }
    }

    /// <summary>A release on a runtime version, with its app spec.</summary>
    public sealed record OnRuntimeVersion : AcceptedRelease
    {
        internal OnRuntimeVersion(
            ImageLabels labels,
            RuntimeVersion runtimeVersion,
            AppSpec spec,
            SemanticVersion? libraryVersion
        )
            : base(labels, libraryVersion)
        {
            RuntimeVersion = runtimeVersion;
            Spec = spec;
        }

        /// <summary>The runtime version.</summary>
        public RuntimeVersion RuntimeVersion { get; }

        /// <summary>The app spec, which is <see cref="AppSpec.Default"/> for an app without the file.</summary>
        public AppSpec Spec { get; }
    }
}
