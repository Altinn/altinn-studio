namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// What an app's source files say about it: which kind of app it is, for a forms app which library version
/// it targets, and what it has at <c>deployment/app.yaml</c>. A case says only what the files prove.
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

    /// <summary>The first target framework of <see cref="AppProject"/>, such as <c>net8.0</c>.</summary>
    public string? TargetFramework =>
        AppProject is ProjectDescription.WellFormed { TargetFrameworks.Count: > 0 } project
            ? project.TargetFrameworks[0]
            : null;

    /// <summary>
    /// Accepts a release of the app, or refuses it. Only an export attribute in <c>.gitattributes</c>, an invalid
    /// <c>deployment/app.yaml</c> and a runtime version that is not clear refuse a release, in that order.
    /// </summary>
    /// <param name="contract">The contract, with the runtime versions this build knows.</param>
    public ReleaseDecision AcceptRelease(AppContract contract) => ReleaseDecision.Accept(this, contract);

    // What the app has at deployment/app.yaml, or null for an app that cannot have the file.
    internal AppSpecFile? SpecFileOfApp =>
        this switch
        {
            FormsApp formsApp => formsApp.SpecFile,
            CustomApp customApp => customApp.SpecFile,
            _ => null,
        };

    // Release decisions use the actual range of the primary library reference. They can sometimes decide the
    // runtime even when the files do not establish a single library major.
    internal FormsAppLibrary? LibraryOfApp => (this as FormsApp.WithLibrary)?.Library;

    /// <summary>
    /// A forms app: an app built on the forms app library, with or without a user interface. It is the kind of app
    /// that Altinn Studio has. The files show one by a project that references an Altinn.App package, or by an index
    /// page that loads the app frontend.
    /// </summary>
    /// <remarks>
    /// Only select a major's rules when the files establish that major. The frontend version, deployment contract
    /// and the version of the library that the SDK will actually restore are separate questions.
    /// </remarks>
    public abstract record FormsApp : AppDescription
    {
        /// <summary>
        /// The last major version of the app frontend that an app loads from the CDN, which goes with Altinn.App v8.
        /// From v9 the backend serves the frontend itself.
        /// </summary>
        public const int LastV8FrontendMajor = 4;

        /// <summary>The last library major that loads the app frontend from the CDN.</summary>
        public const int LastLibraryWithCdnFrontend = 8;

        private FormsApp(ProjectDescription? appProject, ValueList<ProjectDescription> projects, AppSpecFile specFile)
            : base(appProject, projects)
        {
            SpecFile = specFile;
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

        internal sealed record LibrarySource(
            ProjectDescription? AppProject,
            ValueList<ProjectDescription> Projects,
            AppSpecFile SpecFile,
            PackageReference Reference,
            FormsAppLibrary Library
        );

        /// <summary>A project names a readable library version, which may still be a range.</summary>
        public abstract record WithLibrary : FormsApp
        {
            private protected WithLibrary(LibrarySource source, AppFrontendVersion? frontend)
                : base(source.AppProject, source.Projects, source.SpecFile)
            {
                LibraryReference = source.Reference;
                FrontendVersion = frontend;
                Library = source.Library;
            }

            /// <summary>The reference to the primary Altinn.App package.</summary>
            public override PackageReference LibraryReference { get; }

            /// <inheritdoc />
            public override AppFrontendVersion? FrontendVersion { get; }

            /// <summary>The package the app asks for, before restore.</summary>
            public FormsAppLibrary Library { get; }
        }

        /// <summary>A forms app written for v7 of the library.</summary>
        public sealed record V7 : WithLibrary
        {
            internal V7(LibrarySource source, AppFrontendVersion? frontend)
                : base(source, frontend) { }
        }

        /// <summary>A forms app written for v8 of the library.</summary>
        public sealed record V8 : WithLibrary
        {
            internal V8(LibrarySource source, AppFrontendVersion? frontend)
                : base(source, frontend) { }
        }

        /// <summary>A forms app written for v9 of the library.</summary>
        public sealed record V9 : WithLibrary
        {
            internal V9(LibrarySource source, AppFrontendVersion? frontend, V9Description details)
                : base(source, frontend)
            {
                Details = details;
            }

            /// <summary>The app's task UIs as v9 reads them.</summary>
            public V9Description Details { get; }
        }

        /// <summary>The project targets a single major for which the model has no version-specific rules.</summary>
        public sealed record OtherVersion : WithLibrary
        {
            internal OtherVersion(LibrarySource source, AppFrontendVersion? frontend)
                : base(source, frontend) { }
        }

        /// <summary>The package range can give versions from more than one major.</summary>
        public sealed record AmbiguousVersion : WithLibrary
        {
            internal AmbiguousVersion(LibrarySource source, AppFrontendVersion? frontend)
                : base(source, frontend) { }
        }

        /// <summary>
        /// Another Altinn.App package in the same project cannot be confirmed to target the primary package's major.
        /// Both declarations are available on the project.
        /// </summary>
        public sealed record MixedReferences : WithLibrary
        {
            internal MixedReferences(LibrarySource source, AppFrontendVersion? frontend)
                : base(source, frontend) { }
        }

        /// <summary>
        /// The package is of v9 or later and the index page loads an app frontend that goes with v8. An upgrade to
        /// v9 that kept a customized index page leaves an app like this.
        /// </summary>
        public sealed record Inconsistent : WithLibrary
        {
            internal Inconsistent(LibrarySource source, AppFrontendVersion frontend)
                : base(source, frontend)
            {
                FrontendVersion = frontend;
            }

            /// <summary>The app frontend the index page loads, which goes with v8.</summary>
            public override AppFrontendVersion FrontendVersion { get; }
        }

        /// <summary>
        /// Only an index page proves this is a forms app. The page loads an app frontend of version
        /// <see cref="LastV8FrontendMajor"/> or lower. It cannot establish the library's major.
        /// </summary>
        public sealed record LegacyFrontend : FormsApp
        {
            internal LegacyFrontend(
                ProjectDescription? appProject,
                ValueList<ProjectDescription> projects,
                AppFrontendVersion frontend,
                AppSpecFile specFile
            )
                : base(appProject, projects, specFile)
            {
                FrontendVersion = frontend;
            }

            /// <inheritdoc />
            public override PackageReference? LibraryReference => null;

            /// <summary>The older app frontend the index page loads.</summary>
            public override AppFrontendVersion FrontendVersion { get; }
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
                : base(appProject, projects, specFile)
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
    private ProjectDescription(AppFilePath path)
    {
        Path = path;
    }

    /// <summary>The project file.</summary>
    public AppFilePath Path { get; }

    /// <summary>A project file that is well-formed XML.</summary>
    public sealed record WellFormed : ProjectDescription
    {
        internal WellFormed(
            AppFilePath path,
            ValueList<string> targetFrameworks,
            ValueList<PackageReference> packageReferences,
            ValueList<AppFilePath> projectReferences,
            ProjectReferenceItems declarations,
            ProjectReferenceItems? buildPropsReferences
        )
            : base(path)
        {
            TargetFrameworks = targetFrameworks;
            PackageReferences = packageReferences;
            ProjectReferences = projectReferences;
            Declarations = declarations;
            BuildPropsReferences = buildPropsReferences;
        }

        /// <summary>Reference declarations in the project, before expansion or evaluation.</summary>
        public ProjectReferenceItems Declarations { get; }

        /// <summary>Reference declarations in its nearest readable <c>Directory.Build.props</c>, if any.</summary>
        public ProjectReferenceItems? BuildPropsReferences { get; }

        /// <summary>From <c>TargetFramework</c> or <c>TargetFrameworks</c>.</summary>
        public ValueList<string> TargetFrameworks { get; }

        /// <summary>The packages the project references, in the order they are first included.</summary>
        public ValueList<PackageReference> PackageReferences { get; }

        /// <summary>
        /// The projects in the repository that the project references without a condition, in the order they are
        /// declared.
        /// </summary>
        public ValueList<AppFilePath> ProjectReferences { get; }
    }

    /// <summary>A project file that is not well-formed XML, so nothing can be read from it.</summary>
    public sealed record Malformed : ProjectDescription
    {
        internal Malformed(AppFilePath path)
            : base(path) { }
    }

    /// <summary>
    /// A project file that was not read, since the repository's project files take more work to read than a reader
    /// does for one app. No app of a service owner is near that limit.
    /// </summary>
    public sealed record NotRead : ProjectDescription
    {
        internal NotRead(AppFilePath path)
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
