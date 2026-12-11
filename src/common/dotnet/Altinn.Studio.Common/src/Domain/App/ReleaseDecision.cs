using System;
using System.Collections.Generic;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Whether Designer accepts a release of an app, and what an accepted release is.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record ReleaseDecision
{
    private ReleaseDecision() { }

    // What refuses a release is this list, in this order: an export attribute, since then the files were not read as
    // the commit has them, then an invalid deployment/app.yaml, then a runtime version that is not clear. Nothing else
    // that the description holds refuses one.
    internal static ReleaseDecision Accept(AppDescription app, AppContract contract)
    {
        if (app.ExportAttributes.Count > 0)
        {
            return new RefusedExportAttributes(app.ExportAttributes[0], app.ExportAttributes.Skip(1));
        }

        if (app.SpecFileOfApp is AppSpecFile.Present.Invalid invalid)
        {
            return new RefusedSpec(invalid.Problems);
        }

        // A floating version says nothing about what the image holds.
        SemanticVersion? library = app.LibraryOfApp?.SemanticVersion;
        return RuntimeVersionDecision.Decide(app, contract) switch
        {
            RuntimeVersionDecision.Refused refused => new RefusedRuntimeVersion(refused.Refusal),
            RuntimeVersionDecision.OnRuntimeVersion decided => new Accepted(
                new AcceptedRelease.OnRuntimeVersion(
                    contract.ImageLabels,
                    decided.Version,
                    decided.Spec,
                    library,
                    BaseImageLine.Of(app)
                )
            ),
            _ => new Accepted(new AcceptedRelease.WithoutRuntimeVersion(contract.ImageLabels, library)),
        };
    }

    /// <summary>The release is accepted.</summary>
    /// <param name="Release">What was accepted.</param>
    public sealed record Accepted(AcceptedRelease Release) : ReleaseDecision;

    /// <summary>
    /// The release is refused, since a <c>.gitattributes</c> names an export attribute, which changes the archive the
    /// release is read from.
    /// </summary>
    public sealed record RefusedExportAttributes : ReleaseDecision
    {
        internal RefusedExportAttributes(ExportAttributeUse first, IEnumerable<ExportAttributeUse> rest)
        {
            Uses = [first, .. rest];
        }

        /// <summary>Each use, in the order of the files' paths. There is at least one.</summary>
        public ValueList<ExportAttributeUse> Uses { get; }
    }

    /// <summary>The release is refused, since its <c>deployment/app.yaml</c> is not valid.</summary>
    /// <param name="Problems">Each problem, in the order of the file.</param>
    public sealed record RefusedSpec(ValueList<AppSpecProblem> Problems) : ReleaseDecision;

    /// <summary>The release is refused, since its runtime version is not clear.</summary>
    /// <param name="Refusal">Why, with what explains it.</param>
    public sealed record RefusedRuntimeVersion(RuntimeVersionRefusal Refusal) : ReleaseDecision;
}

/// <summary>
/// A release Designer accepted: a release without a runtime version, or one on a runtime version.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record AcceptedRelease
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
            SemanticVersion? libraryVersion,
            BaseImageLine baseImageLine
        )
            : base(labels, libraryVersion)
        {
            RuntimeVersion = runtimeVersion;
            Spec = spec;
            BaseImageLine = baseImageLine;
        }

        /// <summary>The runtime version.</summary>
        public RuntimeVersion RuntimeVersion { get; }

        /// <summary>The app spec, which is <see cref="AppSpec.Default"/> for an app without the file.</summary>
        public AppSpec Spec { get; }

        /// <summary>
        /// The line of base images that Studio's default Dockerfile builds the app on when it has no Dockerfile. Only a
        /// release on a runtime version may leave the Dockerfile out.
        /// </summary>
        public BaseImageLine BaseImageLine { get; }
    }
}
