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
    // the commit has them, then an invalid deployment/app.yaml, then a route path there under the path of the owner's
    // apps, then a runtime version that is not clear, then no Dockerfile where Studio's default does not fit. Nothing
    // else that the description holds refuses one.
    internal static ReleaseDecision Accept(AppDescription app, AppContract contract, ServiceOwnerCode? owner)
    {
        if (app.ExportAttributes.Count > 0)
        {
            return new RefusedExportAttributes(app.ExportAttributes[0], app.ExportAttributes.Skip(1));
        }

        switch (app.SpecFileOfApp)
        {
            case AppSpecFile.Present.Invalid invalid:
                return new RefusedSpec(invalid.Problems);
            case AppSpecFile.Present.Valid valid when owner is { } org:
                List<RoutePathOfApps> paths = RoutePathsOfApps(valid.Spec, org);
                if (paths.Count > 0)
                {
                    return new RefusedRoutePaths(AppRoutes.AppsPath(org), paths[0], paths.Skip(1));
                }

                break;
        }

        // A floating version says nothing about what the image holds.
        SemanticVersion? library = app.LibraryOfApp?.SemanticVersion;
        return RuntimeVersionDecision.Decide(app, contract) switch
        {
            RuntimeVersionDecision.Refused refused => new RefusedRuntimeVersion(refused.Refusal),
            RuntimeVersionDecision.OnRuntimeVersion decided => DockerfileOf(app) switch
            {
                ReleaseDockerfile dockerfile => new Accepted(
                    new AcceptedRelease.OnRuntimeVersion(
                        contract.ImageLabels,
                        decided.Version,
                        decided.Spec,
                        library,
                        dockerfile
                    )
                ),
                _ => new RefusedDockerfile(RefusalOf(app)),
            },
            _ => app.Dockerfile is null
                ? new RefusedDockerfile(new DockerfileRefusal.NotOnRuntimeVersion())
                : new Accepted(new AcceptedRelease.WithoutRuntimeVersion(contract.ImageLabels, library)),
        };
    }

    // Each route path of the spec and of its environments under the path of the owner's apps, the spec's first and
    // then each environment's, in the order of their names.
    private static List<RoutePathOfApps> RoutePathsOfApps(AppSpec spec, ServiceOwnerCode owner)
    {
        var found = new List<RoutePathOfApps>();
        Add(spec.Settings.Routes, "/spec/routes/paths");
        foreach (EnvironmentSettings environment in spec.Environments)
        {
            string name = AppFileJson.Escape(environment.Environment.RegistryName);
            Add(environment.Routes, $"/spec/environments/{name}/routes/paths");
        }

        return found;

        void Add(AppRoutes? routes, string path)
        {
            ValueList<string> paths = routes?.Paths ?? [];
            for (int i = 0; i < paths.Count; i++)
            {
                string value = paths[i];
                if (AppRoutes.IsUnderAppsPath(value, owner))
                {
                    found.Add(new RoutePathOfApps($"{path}/{i}", value));
                }
            }
        }
    }

    // The app's own Dockerfile, or else Studio's default for the line a forms app on v9 or later gives, when its
    // project builds the assembly the default starts, or null.
    private static ReleaseDockerfile? DockerfileOf(AppDescription app) =>
        app switch
        {
            { Dockerfile: { } own } => new ReleaseDockerfile.Own(own),
            AppDescription.FormsApp.LibraryV9OrLater
            {
                BaseImageLine: { } line,
                AppProject: ProjectDescription.WellFormed
                {
                    AssemblyName: ReleaseDockerfile.FormsAppDefault.AssemblyName,
                },
            } => new ReleaseDockerfile.FormsAppDefault(line),
            _ => null,
        };

    // Why Studio's default does not fit an app without a Dockerfile, which DockerfileOf gives none.
    private static DockerfileRefusal RefusalOf(AppDescription app) =>
        app switch
        {
            AppDescription.FormsApp.LibraryV9OrLater { BaseImageLine: null } => new DockerfileRefusal.NoBaseImageLine(),
            AppDescription.FormsApp.LibraryV9OrLater { AppProject: ProjectDescription.WellFormed project } =>
                new DockerfileRefusal.OtherAssemblyName(project.AssemblyName),
            _ => new DockerfileRefusal.OtherKindOfApp(),
        };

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

    /// <summary>
    /// The release is refused, since its <c>deployment/app.yaml</c> routes paths under <see cref="AppsPath"/>, the path
    /// of the apps of the service owner the release is for. Each of its apps answers under its own path there, and the
    /// app answers under its own without a route.
    /// </summary>
    public sealed record RefusedRoutePaths : ReleaseDecision
    {
        internal RefusedRoutePaths(string appsPath, RoutePathOfApps first, IEnumerable<RoutePathOfApps> rest)
        {
            AppsPath = appsPath;
            Paths = [first, .. rest];
        }

        /// <summary>The path of the service owner's apps, such as <c>/ttd/</c>.</summary>
        public string AppsPath { get; }

        /// <summary>
        /// Each route path under it, the spec's first and then each environment's. There is at least one.
        /// </summary>
        public ValueList<RoutePathOfApps> Paths { get; }
    }

    /// <summary>The release is refused, since its runtime version is not clear.</summary>
    /// <param name="Refusal">Why, with what explains it.</param>
    public sealed record RefusedRuntimeVersion(RuntimeVersionRefusal Refusal) : ReleaseDecision;

    /// <summary>The release is refused, since the app has no Dockerfile, and Studio's default does not fit it.</summary>
    /// <param name="Refusal">Why the default does not fit.</param>
    public sealed record RefusedDockerfile(DockerfileRefusal Refusal) : ReleaseDecision;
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

    /// <summary>
    /// A release without a runtime version, which gets the setup v8 apps have and has no app spec. The build builds it
    /// with the app's Dockerfile.
    /// </summary>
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
            ReleaseDockerfile dockerfile
        )
            : base(labels, libraryVersion)
        {
            RuntimeVersion = runtimeVersion;
            Spec = spec;
            Dockerfile = dockerfile;
        }

        /// <summary>The runtime version.</summary>
        public RuntimeVersion RuntimeVersion { get; }

        /// <summary>The app spec, which is <see cref="AppSpec.Default"/> for an app without the file.</summary>
        public AppSpec Spec { get; }

        /// <summary>The Dockerfile the build builds the app with.</summary>
        public ReleaseDockerfile Dockerfile { get; }
    }
}
