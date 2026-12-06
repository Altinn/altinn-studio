using System;
using System.Collections.Generic;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Whether Designer accepts a release of an app, and what an accepted release is.</summary>
public abstract record ReleaseDecision
{
    private ReleaseDecision() { }

    // What refuses a release is this list, in this order: an invalid deployment/app.yaml, then a runtime version that
    // is not clear. Nothing else that the description holds refuses one.
    internal static ReleaseDecision Accept(AppDescription app, AppContract contract)
    {
        AppSpecFile? file = app switch
        {
            AppDescription.FormsApp formsApp => formsApp.SpecFile,
            AppDescription.CustomApp customApp => customApp.SpecFile,
            _ => null,
        };
        if (file is AppSpecFile.Present.Invalid invalid)
        {
            return new RefusedSpec(invalid.Problems);
        }

        AppSpec? spec = file is AppSpecFile.Present.Valid valid ? valid.Spec : null;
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
            _ => new Accepted(new AcceptedRelease.WithoutRuntimeVersion(contract.ImageLabels, library)),
        };
    }

    // A floating version says nothing about what the image holds.
    private static SemanticVersion? LibraryVersion(AppDescription app) =>
        app switch
        {
            AppDescription.FormsApp.LibraryV8OrEarlier { Library.SemanticVersion: { } version } => version,
            AppDescription.FormsApp.LibraryV9OrLater { Library.SemanticVersion: { } version } => version,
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

/// <summary>
/// A release Designer accepted: a release without a runtime version, or one on a runtime version.
/// </summary>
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

    /// <summary>A release without a runtime version, which gets the setup v8 apps have and has no app spec.</summary>
    public sealed record WithoutRuntimeVersion : AcceptedRelease
    {
        internal WithoutRuntimeVersion(ImageLabels labels, SemanticVersion? libraryVersion)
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
