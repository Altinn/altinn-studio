using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// What an app's source files say about it: which kind of app it is, for a forms app which generation of the forms app
/// library it is written for, and what it has at <c>deployment/app.yaml</c>. A case says only what the files prove.
/// </summary>
/// <remarks>
/// Only <see cref="AppDescriptionReader"/> creates one, so a case holds what the reader found and nothing that
/// contradicts it.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record AppDescription
{
    private AppDescription(ProjectDescription? appProject, ValueList<ProjectDescription> projects)
    {
        AppProject = appProject;
        Projects = projects;
    }

    /// <summary>
    /// The project the app is built from, or <c>null</c> when the repository does not show which one it is.
    /// </summary>
    /// <remarks>
    /// It is <c>App/App.csproj</c>, which the app template creates and its Dockerfile publishes. An app that has
    /// renamed it has one project in <c>App</c>, and that is then the one. Failing both, it is the repository's only
    /// project. Of the 1,252 apps deployed to production or tt02 in November 2026 whose repositories could be read,
    /// 1,248 have <c>App/App.csproj</c>, three have another single project in <c>App</c>, and one has a single
    /// project elsewhere.
    /// </remarks>
    public ProjectDescription? AppProject { get; }

    /// <summary>
    /// Every project file in the repository, in the order of their paths. They include <see cref="AppProject"/>, and
    /// test and library projects.
    /// </summary>
    public ValueList<ProjectDescription> Projects { get; }

    /// <summary>
    /// Each export attribute a <c>.gitattributes</c> names, in the order of the files' paths. A release is read from an
    /// archive that these change, so any of them refuses it.
    /// </summary>
    public ValueList<ExportAttributeUse> ExportAttributes { get; internal init; } = [];

    /// <summary>
    /// The Dockerfile the build builds the app with: <c>Dockerfile</c>, or else <c>App/Dockerfile</c>, as the names are
    /// written. It is <c>null</c> for an app with neither, which a release on a runtime version may be.
    /// </summary>
    public AppPath? Dockerfile { get; internal init; }

    /// <summary>The first target framework of <see cref="AppProject"/>, such as <c>net8.0</c>.</summary>
    public string? TargetFramework => (AppProject as ProjectDescription.WellFormed)?.TargetFramework.First;

    /// <summary>
    /// Accepts a release of the app, or refuses it. Only an export attribute in <c>.gitattributes</c>, an invalid
    /// <c>deployment/app.yaml</c>, an app that builds the libraries from their source, a runtime version that is not
    /// clear and no Dockerfile where Studio's default does not fit refuse a release, in that order.
    /// </summary>
    /// <param name="contract">The contract, with the runtime versions this build knows.</param>
    public ReleaseDecision AcceptRelease(AppContract contract) => ReleaseDecision.Accept(this, contract);

    /// <summary>
    /// Decides the runtime version of the app, and with it the setup the runtime gives it, whether or not a release of
    /// it would be accepted. <see cref="AcceptRelease"/> refuses a release whose runtime version this refuses.
    /// </summary>
    /// <param name="contract">The contract, with the runtime versions this build knows.</param>
    /// <param name="declared">
    /// The runtime version of the forms app library that a developer declares for a local run, for an app whose files
    /// do not show it, or <c>null</c> to decide from the files alone, as a release is decided.
    /// </param>
    public RuntimeVersionDecision DecideRuntimeVersion(AppContract contract, RuntimeVersion? declared = null) =>
        RuntimeVersionDecision.Decide(this, contract, declared);

    // What the app has at deployment/app.yaml, or null for an app that cannot have the file.
    internal AppSpecFile? SpecFileOfApp =>
        this switch
        {
            FormsApp formsApp => formsApp.SpecFile,
            CustomApp customApp => customApp.SpecFile,
            _ => null,
        };

    // The Altinn.App package of a forms app whose files show one. A v8 app that gets the libraries through a package of
    // its own has none, and neither has a forms app whose generation the files do not show.
    internal FormsAppLibrary? LibraryOfApp =>
        this switch
        {
            FormsApp.LibraryV8OrEarlier v8 => v8.Library,
            FormsApp.LibraryV9OrLater v9 => v9.Library,
            FormsApp.Inconsistent inconsistent => inconsistent.Library,
            _ => null,
        };

    /// <summary>
    /// A forms app: an app built on the forms app library, with or without a user interface. It is the kind of app
    /// that Altinn Studio has. The files show one by a project that references an Altinn.App package, by a project that
    /// references the libraries' source and the runtime version that source declares, or by an index page that loads
    /// the app frontend.
    /// </summary>
    /// <remarks>
    /// It has what the files say, and each case adds what that proves.
    /// </remarks>
    public abstract record FormsApp : AppDescription
    {
        /// <summary>
        /// The last major version of the app frontend that an app loads from the CDN, which goes with Altinn.App v8.
        /// From v9 the backend serves the frontend itself.
        /// </summary>
        public const int LastV8FrontendMajor = 4;

        private FormsApp(
            ProjectDescription? appProject,
            ValueList<ProjectDescription> projects,
            AppSpecFile specFile,
            FormsAppLibrary? library
        )
            : base(appProject, projects)
        {
            SpecFile = specFile;
            BaseImageLine =
                appProject
                    is ProjectDescription.WellFormed { TargetFramework: ProjectTargetFramework.Dotnet dotnet } project
                && project.Path.Equals(AppPaths.Project, StringComparison.Ordinal)
                && library?.SemanticVersion is { } version
                    ? new BaseImageLine(version.Major, dotnet.Framework)
                    : null;
        }

        /// <summary>
        /// The reference to an Altinn.App package that <see cref="AppDescription.AppProject"/> has, itself or
        /// through a project it references, or <c>null</c> when it has none. Its version is <c>null</c> when it
        /// cannot be resolved. A case that always has one says so in its type.
        /// </summary>
        public abstract PackageReference? LibraryReference { get; }

        /// <summary>
        /// The app frontend version that the index page loads, or <c>null</c> when the app has no such page or the
        /// page names none. A case that always has one says so in its type.
        /// </summary>
        public abstract AppFrontendVersion? FrontendVersion { get; }

        /// <summary>What the app has at <c>deployment/app.yaml</c>.</summary>
        public AppSpecFile SpecFile { get; }

        /// <summary>
        /// The line of forms app base images the build gives: the major of the Altinn.App package and the .NET version
        /// <see cref="AppPaths.Project"/> builds for. It is <c>null</c> when the app's project is another, does not
        /// build for one <see cref="DotnetTargetFramework"/>, or references no package of one version. The index page
        /// has no part in it. Studio has images, and a default Dockerfile, only for some lines, and none of v8.
        /// </summary>
        public BaseImageLine? BaseImageLine { get; }

        /// <summary>
        /// A forms app written for v8 or earlier of the library. The package proves it. When no project in the
        /// repository references an Altinn.App package, the index page does, by loading an app frontend of version
        /// <see cref="LastV8FrontendMajor"/> or lower.
        /// </summary>
        public sealed record LibraryV8OrEarlier : FormsApp
        {
            internal LibraryV8OrEarlier(
                ProjectDescription? appProject,
                ValueList<ProjectDescription> projects,
                PackageReference? libraryReference,
                AppFrontendVersion? frontendVersion,
                AppSpecFile specFile,
                FormsAppLibrary? library
            )
                : base(appProject, projects, specFile, library)
            {
                LibraryReference = libraryReference;
                FrontendVersion = frontendVersion;
                Library = library;
            }

            /// <inheritdoc />
            public override PackageReference? LibraryReference { get; }

            /// <inheritdoc />
            public override AppFrontendVersion? FrontendVersion { get; }

            /// <summary>
            /// The Altinn.App package, or <c>null</c> when the index page is the proof: the app then gets
            /// Altinn.App through a package of its own.
            /// </summary>
            public FormsAppLibrary? Library { get; }
        }

        /// <summary>
        /// A forms app written for v9 or later of the library, which the package proves and no index page contradicts.
        /// </summary>
        public sealed record LibraryV9OrLater : FormsApp
        {
            internal LibraryV9OrLater(
                ProjectDescription? appProject,
                ValueList<ProjectDescription> projects,
                PackageReference libraryReference,
                AppFrontendVersion? frontendVersion,
                AppSpecFile specFile,
                FormsAppLibrary library,
                V9Description v9
            )
                : base(appProject, projects, specFile, library)
            {
                LibraryReference = libraryReference;
                FrontendVersion = frontendVersion;
                Library = library;
                V9 = v9;
            }

            /// <summary>The reference to the Altinn.App package.</summary>
            public override PackageReference LibraryReference { get; }

            /// <inheritdoc />
            public override AppFrontendVersion? FrontendVersion { get; }

            /// <summary>The Altinn.App package.</summary>
            public FormsAppLibrary Library { get; }

            /// <summary>What only this generation has.</summary>
            public V9Description V9 { get; }
        }

        /// <summary>
        /// A forms app that builds the Altinn.App libraries from their source: no project the app is built from
        /// references an Altinn.App package, and one references <see cref="FormsAppLibrary.LibraryProjectNames"/> in the
        /// checkout that holds the app, as the in-repo test apps and an app built against a checkout of the libraries
        /// do. The referenced projects declare the runtime version they implement, which proves it, and Studio has no
        /// release of such an app, since it builds only apps on the Altinn.App packages.
        /// </summary>
        public sealed record LibrarySource : FormsApp
        {
            internal LibrarySource(
                ProjectDescription? appProject,
                ValueList<ProjectDescription> projects,
                AppFrontendVersion? frontendVersion,
                AppSpecFile specFile,
                ValueList<string> libraryProjects,
                RuntimeVersion runtimeVersion,
                int? libraryMajor
            )
                : base(appProject, projects, specFile, library: null)
            {
                FrontendVersion = frontendVersion;
                LibraryProjects = libraryProjects;
                RuntimeVersion = runtimeVersion;
                LibraryMajor = libraryMajor;
            }

            /// <summary>The app references no Altinn.App package, so it is <c>null</c>.</summary>
            public override PackageReference? LibraryReference => null;

            /// <inheritdoc />
            public override AppFrontendVersion? FrontendVersion { get; }

            /// <summary>
            /// The projects of the libraries' source that the app references, from the app's root, with a <c>..</c>
            /// for each folder above it, such as <c>../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj</c>.
            /// There is at least one.
            /// </summary>
            public ValueList<string> LibraryProjects { get; }

            /// <summary>
            /// The runtime version the projects declare in
            /// <see cref="AppDescriptionReader.RuntimeVersionProperty"/>, which each of them declares the same.
            /// </summary>
            public RuntimeVersion RuntimeVersion { get; }

            /// <summary>
            /// The major of the versions the source builds, from the version it builds when no release tag says
            /// otherwise, such as 9 for <c>9.0.0-preview.0</c>, or <c>null</c> when the projects do not set one.
            /// </summary>
            public int? LibraryMajor { get; }
        }

        /// <summary>
        /// A forms app whose files contradict each other, so that it is of no generation: the package is of v9 or
        /// later, and the index page loads an app frontend that goes with v8. An upgrade to v9 that kept a
        /// customized index page leaves an app like this.
        /// </summary>
        public sealed record Inconsistent : FormsApp
        {
            internal Inconsistent(
                ProjectDescription? appProject,
                ValueList<ProjectDescription> projects,
                PackageReference libraryReference,
                AppFrontendVersion frontendVersion,
                AppSpecFile specFile,
                FormsAppLibrary library
            )
                : base(appProject, projects, specFile, library)
            {
                LibraryReference = libraryReference;
                FrontendVersion = frontendVersion;
                Library = library;
            }

            /// <summary>The reference to the Altinn.App package, of v9 or later.</summary>
            public override PackageReference LibraryReference { get; }

            /// <summary>The app frontend the index page loads, which goes with v8.</summary>
            public override AppFrontendVersion FrontendVersion { get; }

            /// <summary>The Altinn.App package, of v9 or later.</summary>
            public FormsAppLibrary Library { get; }
        }

        /// <summary>
        /// A forms app whose generation the files do not show. <see cref="Reason"/> says why.
        /// </summary>
        public sealed record UnknownGeneration : FormsApp
        {
            internal UnknownGeneration(
                ProjectDescription? appProject,
                ValueList<ProjectDescription> projects,
                PackageReference? libraryReference,
                AppFrontendVersion? frontendVersion,
                AppSpecFile specFile,
                UnknownGenerationReason reason
            )
                : base(appProject, projects, specFile, library: null)
            {
                LibraryReference = libraryReference;
                FrontendVersion = frontendVersion;
                Reason = reason;
            }

            /// <inheritdoc />
            public override PackageReference? LibraryReference { get; }

            /// <inheritdoc />
            public override AppFrontendVersion? FrontendVersion { get; }

            /// <summary>Why the files do not show the generation.</summary>
            public UnknownGenerationReason Reason { get; }
        }
    }

    /// <summary>
    /// An app that is not a forms app and has <c>deployment/app.yaml</c>, which sets its runtime version. No project
    /// references an Altinn.App package, and no index page loads the app frontend.
    /// </summary>
    public sealed record CustomApp : AppDescription
    {
        internal CustomApp(
            ProjectDescription? appProject,
            ValueList<ProjectDescription> projects,
            AppSpecFile.Present specFile
        )
            : base(appProject, projects)
        {
            SpecFile = specFile;
        }

        /// <summary>The app's <c>deployment/app.yaml</c>.</summary>
        public AppSpecFile.Present SpecFile { get; }
    }

    /// <summary>
    /// An app that the files do not show to be of a kind this model knows: no project that could be read references
    /// an Altinn.App package, no index page loads the app frontend, and there is no <c>deployment/app.yaml</c>.
    /// </summary>
    public sealed record Unrecognized : AppDescription
    {
        internal Unrecognized(ProjectDescription? appProject, ValueList<ProjectDescription> projects)
            : base(appProject, projects) { }
    }
}

/// <summary>Why an app's files do not show which generation of the library a forms app is written for.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum UnknownGenerationReason
{
    /// <summary>The version of the Altinn.App reference cannot be resolved.</summary>
    VersionNotResolved,

    /// <summary>
    /// The version of the Altinn.App reference is not one NuGet reads, or is a range with a floating bound, which this
    /// does not read.
    /// </summary>
    VersionNotReadable,

    /// <summary>
    /// The app's project references no Altinn.App package itself, and the nearest projects it references that do
    /// reference different versions. NuGet decides which one the app gets.
    /// </summary>
    ProjectsDisagree,

    /// <summary>
    /// A project references an Altinn.App package, but not the app's project or one that it references, or nothing
    /// says which project the app is built from.
    /// </summary>
    NotReferencedByAppProject,

    /// <summary>
    /// No project references an Altinn.App package, and the index page loads an app frontend later than
    /// <see cref="AppDescription.FormsApp.LastV8FrontendMajor"/>.
    /// </summary>
    FrontendNotOfV8,
}

/// <summary>A project file of an app.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record ProjectDescription
{
    private ProjectDescription(AppPath path)
    {
        Path = path;
    }

    /// <summary>The project file.</summary>
    public AppPath Path { get; }

    /// <summary>A project file that is well-formed XML.</summary>
    public sealed record WellFormed : ProjectDescription
    {
        internal WellFormed(
            AppPath path,
            ProjectTargetFramework targetFramework,
            string assemblyName,
            ValueList<PackageReference> packageReferences,
            ValueList<AppPath> projectReferences,
            ProjectReferenceItems declarations,
            ProjectReferenceItems? buildPropsReferences
        )
            : base(path)
        {
            TargetFramework = targetFramework;
            AssemblyName = assemblyName;
            PackageReferences = packageReferences;
            ProjectReferences = projectReferences;
            Declarations = declarations;
            BuildPropsReferences = buildPropsReferences;
        }

        /// <summary>Reference declarations in the project, before expansion or evaluation.</summary>
        public ProjectReferenceItems Declarations { get; }

        /// <summary>Reference declarations in the nearest <c>Directory.Build.props</c>, if it exists and parses.</summary>
        public ProjectReferenceItems? BuildPropsReferences { get; }

        /// <summary>What the project builds for.</summary>
        public ProjectTargetFramework TargetFramework { get; }

        /// <summary>
        /// The name of the assembly the project builds, as MSBuild gives it: <c>AssemblyName</c>, or else the project
        /// file's name without <c>.csproj</c>.
        /// </summary>
        public string AssemblyName { get; }

        /// <summary>The packages the project references, in the order they are first included.</summary>
        public ValueList<PackageReference> PackageReferences { get; }

        /// <summary>
        /// The projects in the repository that the project references without a condition, in the order they are
        /// declared.
        /// </summary>
        public ValueList<AppPath> ProjectReferences { get; }
    }

    /// <summary>A project file that is not well-formed XML, so nothing can be read from it.</summary>
    public sealed record Malformed : ProjectDescription
    {
        internal Malformed(AppPath path)
            : base(path) { }
    }

    /// <summary>
    /// A project file that was not read, since the repository's project files take more work to read than a reader
    /// does for one app. No app of a service owner is near that limit.
    /// </summary>
    public sealed record NotRead : ProjectDescription
    {
        internal NotRead(AppPath path)
            : base(path) { }
    }
}

/// <summary>A NuGet package that a project references.</summary>
/// <param name="Name">The package ID, as written in the project.</param>
/// <param name="Version">
/// The version asked for, as written, with properties and central package management resolved, or <c>null</c> when
/// it cannot be resolved. It is known only for a package that one element includes, without a condition, and from a
/// property or a central version only when no file it is read from imports another. What an update, a removal, a
/// second include, a condition or an import leaves is for MSBuild and NuGet to say, so it is <c>null</c> here.
/// </param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record PackageReference(string Name, string? Version);

/// <summary>An Altinn.App package that a project references, with a version NuGet reads.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record FormsAppLibrary
{
    private FormsAppLibrary(string name, string version, PackageVersionRange versions)
    {
        Name = name;
        Version = version;
        Versions = versions;
        SemanticVersion = versions.Exact;
        Major = (versions.Exact ?? versions.Lowest)?.Major ?? 0;
    }

    /// <summary>The primary API package name.</summary>
    public const string ApiPackageName = "Altinn.App.Api";

    /// <summary>The core library package name.</summary>
    public const string CorePackageName = "Altinn.App.Core";

    /// <summary>The Altinn.App packages, in the order an app's package is chosen from.</summary>
    public static IReadOnlyList<string> PackageNames { get; } =
    [ApiPackageName, ApiPackageName + ExperimentalSuffix, CorePackageName, CorePackageName + ExperimentalSuffix];

    /// <summary>
    /// The packages that a version of the Altinn.App libraries is published as, <c>Altinn.App.Api</c> first, which
    /// every version has. A version has those that existed then: <c>Altinn.App.Common</c> and
    /// <c>Altinn.App.PlatformServices</c> until v7, <c>Altinn.App.Core</c> from v7 and <c>Altinn.App.Clients.Fiks</c>
    /// in v8. Each carries the assembly of its name, also in a build of a pull request.
    /// </summary>
    public static IReadOnlyList<string> LibraryPackageNames { get; } =
    [
        "Altinn.App.Api",
        "Altinn.App.Core",
        "Altinn.App.Clients.Fiks",
        "Altinn.App.Common",
        "Altinn.App.PlatformServices",
    ];

    /// <summary>
    /// What a build of a pull request adds to the name of each package it publishes, as in
    /// <c>Altinn.App.Api.Experimental</c>. Its versions name the pull request, such as <c>8.7.0-pr.1973.name.hash</c>
    /// or <c>9.0.0-preview.17.pr.22471.g4918d52e</c>. See <see cref="RuntimeVersionSupport.ExperimentalFrom"/>.
    /// </summary>
    public const string ExperimentalSuffix = ".Experimental";

    /// <summary>The package, such as <c>Altinn.App.Api</c> or <c>Altinn.App.Core.Experimental</c>.</summary>
    public string Name { get; }

    /// <summary>Whether the package is from a build of a pull request. See <see cref="ExperimentalSuffix"/>.</summary>
    public bool IsExperimental => Name.EndsWith(ExperimentalSuffix, StringComparison.Ordinal);

    /// <summary>
    /// The packages of the version this package belongs to: <see cref="LibraryPackageNames"/>, with
    /// <see cref="ExperimentalSuffix"/> when <see cref="IsExperimental"/>.
    /// </summary>
    public IReadOnlyList<string> VersionPackageNames
    {
        get
        {
            if (!IsExperimental)
            {
                return LibraryPackageNames;
            }

            var names = new List<string>(LibraryPackageNames.Count);
            foreach (string name in LibraryPackageNames)
            {
                names.Add(name + ExperimentalSuffix);
            }

            return names;
        }
    }

    /// <summary>The version, as <see cref="PackageReference.Version"/> gives it.</summary>
    public string Version { get; }

    /// <summary>
    /// The major of the lowest version the reference can give, such as 8 for <c>8.5.0</c>, <c>8.*</c> or
    /// <c>[8.0.0,10.0.0)</c>, and 0 for a range without a lowest version.
    /// </summary>
    public int Major { get; }

    /// <summary>
    /// The one version the reference gives, as NuGet writes it, such as <c>8.11.0</c> for <c>8.11</c> or
    /// <c>[08.11.0.0]</c>, or <c>null</c> when it can give more, as <c>8.*</c> or <c>[8.0.0,9.0.0)</c> can.
    /// </summary>
    public SemanticVersion? SemanticVersion { get; }

    /// <summary>The versions the reference can give.</summary>
    internal PackageVersionRange Versions { get; }

    /// <summary>
    /// Whether the reference targets a single conventional major version (including ranges ending just before the next
    /// stable major, such as <c>[8.0,9.0)</c>, or floating <c>8.*</c>).
    /// </summary>
    public bool TargetsMajor(int major) => Versions.TargetMajor == major;

    /// <summary>
    /// Reads a reference to one of <see cref="PackageNames"/> whose version NuGet reads: an exact version, a range in
    /// brackets or a floating version. A reference to any other package is not an Altinn.App package, whatever its
    /// version.
    /// </summary>
    public static bool TryParse(PackageReference reference, [NotNullWhen(true)] out FormsAppLibrary? package)
    {
        package =
            FindName(reference.Name) is { } name
            && reference.Version is { } version
            && PackageVersionRange.Read(version) is { } versions
                ? new FormsAppLibrary(name, version, versions)
                : null;
        return package is not null;
    }

    /// <summary>
    /// The project files of the Altinn.App libraries' source that an app can reference instead of
    /// <see cref="PackageNames"/>, <c>Altinn.App.Api.csproj</c> first.
    /// </summary>
    public static IReadOnlyList<string> LibraryProjectNames { get; } =
    [ApiPackageName + ".csproj", CorePackageName + ".csproj"];

    /// <summary>
    /// Whether a file name is one of <see cref="LibraryProjectNames"/>, in any case, since a file system that ignores
    /// case finds the file by either.
    /// </summary>
    public static bool IsLibraryProject(string? fileName)
    {
        foreach (string name in LibraryProjectNames)
        {
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an assembly is one of the Altinn.App libraries', of any version: its name is one of
    /// <see cref="LibraryPackageNames"/>. Assembly names are compared exactly.
    /// </summary>
    public static bool IsLibraryAssembly(string? name)
    {
        foreach (string package in LibraryPackageNames)
        {
            if (string.Equals(package, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the name in <see cref="PackageNames"/> that a package ID is, in that casing, or <c>null</c> when the ID
    /// is not an Altinn.App package. NuGet compares package IDs without regard to case.
    /// </summary>
    public static string? FindName(string? packageId)
    {
        foreach (string name in PackageNames)
        {
            if (string.Equals(name, packageId, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return null;
    }
}
