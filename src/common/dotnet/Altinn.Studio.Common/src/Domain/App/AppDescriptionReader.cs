using System;
using System.Collections.Generic;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Reads an <see cref="AppDescription"/> from an app's project files, the <c>Directory.Build.props</c> and
/// <c>Directory.Packages.props</c> beside them, its index page, the settings files of its UI folders and
/// <c>deployment/app.yaml</c>.
/// </summary>
/// <remarks>
/// Files arrive before the kind of app and its generation are known, so it reads what any case may need, and
/// <see cref="Build"/> picks the case. It guesses nothing, and says unknown where only MSBuild, NuGet or a browser
/// could say more.
/// A project gets the properties and package references of the nearest <c>Directory.Build.props</c> and the
/// central package versions of the nearest <c>Directory.Packages.props</c>, as MSBuild imports them. The app's
/// library is the first of <see cref="FormsAppLibrary.PackageNames"/> that
/// <see cref="AppDescription.AppProject"/> references, or else the first that the nearest projects it references do,
/// since the app's project may get it through a library project of its own. A reference out of the app to the
/// libraries' source among them makes the app one that builds the libraries from source. When those projects reference different
/// versions, which one the app gets is NuGet's to say. A version that comes from a property or a central version is
/// not known when a file it is read from imports another. A project that the app's project does not reference, such
/// as its tests, says that the app is a forms app but not which generation it is written for.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppDescriptionReader : IAppSourceReader
{
    private const int LastV8Major = 8;

    // Where the build looks for the app's Dockerfile, in its order. The build's file system tells case apart.
    private static readonly string[] DockerfilePaths = [AppPaths.Dockerfile, AppPaths.App + "/" + AppPaths.Dockerfile];

    // What describing one app may cost: an element applied to a project costs one, and so does each character of a
    // property's value and of the names an item lists. The project files of an app need a few thousand. Projects
    // past the limit are not read, so that a repository made to cost more does not.
    private const int MaxWork = 1_000_000;

    private readonly Dictionary<AppPath, ProjectFile> _projects = [];
    private readonly HashSet<AppPath> _malformedProjects = [];

    // By directory. A malformed file is null: MSBuild takes the nearest file, and could not have imported it.
    private readonly Dictionary<string, ProjectFile?> _buildProps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProjectFile?> _packagesProps = new(StringComparer.Ordinal);
    private readonly V9DescriptionReader _v9 = new();
    private readonly SortedDictionary<string, (AppPath Path, List<ExportAttributeKind> Found)> _exportAttributes = new(
        StringComparer.Ordinal
    );
    private readonly Dictionary<string, AppPath> _dockerfiles = new(StringComparer.Ordinal);
    private AppFrontendVersion? _frontendVersion;
    private AppSpecFile _specFile = new AppSpecFile.Absent();

    private enum FileKind
    {
        Other,
        Project,
        BuildProps,
        PackagesProps,
    }

    /// <inheritdoc />
    public bool Needs(AppPath path) =>
        IsDockerfile(path)
        || IsSpecFile(path)
        || IsAttributesFile(path)
        || Kind(path) != FileKind.Other
        || path.Equals(AppPaths.Index, StringComparison.OrdinalIgnoreCase)
        || _v9.Needs(path);

    /// <inheritdoc />
    public void Read(AppPath path, ReadOnlyMemory<byte> content)
    {
        if (IsDockerfile(path))
        {
            _dockerfiles[path.Value] = path;
        }
        else if (IsAttributesFile(path))
        {
            _exportAttributes[path.Value] = (
                path,
                ExportAttributeUse.Read(System.Text.Encoding.UTF8.GetString(content.ToArray()))
            );
        }
        else if (IsSpecFile(path))
        {
            _specFile = AppSpecParser.Read(content);
        }
        else if (path.Equals(AppPaths.Index, StringComparison.OrdinalIgnoreCase))
        {
            _frontendVersion = AppFrontendVersionReader.Read(content);
        }
        else if (_v9.Needs(path))
        {
            _v9.Read(path, content);
        }
        else if (Kind(path) != FileKind.Other)
        {
            Add(path, ProjectFile.TryParse(content, out ProjectFile? file) ? file : null);
        }
    }

    /// <summary>Describes the app from the files read so far.</summary>
    public AppDescription Build() =>
        Describe() with
        {
            Dockerfile = DockerfilePaths
                .Select(name => _dockerfiles.TryGetValue(name, out AppPath? path) ? path : null)
                .FirstOrDefault(path => path is not null),
            ExportAttributes =
            [
                .. _exportAttributes.Values.SelectMany(file =>
                    file.Found.Select(attribute => new ExportAttributeUse(file.Path, attribute))
                ),
            ],
        };

    private AppDescription Describe()
    {
        var paths = new List<AppPath>(_projects.Keys);
        paths.AddRange(_malformedProjects);
        paths.Sort();

        // Paths differ in case between apps written on Windows and the references to them.
        var byPath = new Dictionary<string, AppPath>(StringComparer.OrdinalIgnoreCase);
        foreach (AppPath path in paths)
        {
            byPath[path.Value] = path;
        }

        // The app's project is described first, so that it is read whatever else the repository holds.
        AppPath? appProjectPath = FindAppProject(paths);
        var budget = new WorkBudget(MaxWork);
        var described = new Dictionary<AppPath, ProjectDescription>(paths.Count);
        if (appProjectPath is not null)
        {
            described[appProjectPath] = Describe(appProjectPath, byPath, budget);
        }

        var projects = new ProjectDescription[paths.Count];
        for (int i = 0; i < paths.Count; i++)
        {
            if (!described.TryGetValue(paths[i], out ProjectDescription? project))
            {
                project = Describe(paths[i], byPath, budget);
                described[paths[i]] = project;
            }

            projects[i] = project;
        }

        ProjectDescription? appProject = appProjectPath is null ? null : described[appProjectPath];
        ValueList<ProjectDescription> all = [.. projects];
        (PackageReference? reference, bool disagree, string? source) = FindLibraryReference(appProject, described);
        AppFrontendVersion? frontend = _frontendVersion;
        AppSpecFile spec = _specFile;
        if (source is not null)
        {
            return new AppDescription.FormsApp.LibraryFromSource(appProject, all, frontend, spec, source);
        }

        FormsAppLibrary? package = null;
        _ = reference is not null && !disagree && FormsAppLibrary.TryParse(reference, out package);
        bool frontendOfV8 = frontend is { Major: <= AppDescription.FormsApp.LastV8FrontendMajor };

        // The package says which generation the app is written for. A page that loads an app frontend of v8
        // contradicts a package of v9, and is the proof of v8 when the repository has no reference to Altinn.App at
        // all.
        if (reference is not null && package is { Major: > LastV8Major })
        {
            return frontend is not null && frontendOfV8
                ? new AppDescription.FormsApp.Inconsistent(appProject, all, reference, frontend, spec, package)
                : new AppDescription.FormsApp.LibraryV9OrLater(
                    appProject,
                    all,
                    reference,
                    frontend,
                    spec,
                    package,
                    _v9.Build()
                );
        }

        if (package is not null)
        {
            return new AppDescription.FormsApp.LibraryV8OrEarlier(appProject, all, reference, frontend, spec, package);
        }

        if (reference is not null)
        {
            return Unknown(
                disagree ? UnknownGenerationReason.ProjectsDisagree
                : reference.Version is null ? UnknownGenerationReason.VersionNotResolved
                : UnknownGenerationReason.VersionNotReadable
            );
        }

        if (AnyReferencesTheLibrary(projects))
        {
            return Unknown(UnknownGenerationReason.NotReferencedByAppProject);
        }

        if (frontendOfV8)
        {
            return new AppDescription.FormsApp.LibraryV8OrEarlier(appProject, all, null, frontend, spec, null);
        }

        if (frontend is not null)
        {
            return Unknown(UnknownGenerationReason.FrontendNotOfV8);
        }

        return spec is AppSpecFile.Present present
            ? new AppDescription.CustomApp(appProject, all, present)
            : new AppDescription.Unrecognized(appProject, all);

        AppDescription.FormsApp.UnknownGeneration Unknown(UnknownGenerationReason reason) =>
            new(appProject, all, reference, frontend, spec, reason);
    }

    private static bool IsAttributesFile(AppPath path) =>
        string.Equals(path.FileName, ExportAttributeUse.FileName, StringComparison.Ordinal);

    private static bool IsSpecFile(AppPath path) => string.Equals(path.Value, AppPaths.Spec, StringComparison.Ordinal);

    private static bool IsDockerfile(AppPath path) => Array.IndexOf(DockerfilePaths, path.Value) >= 0;

    private static FileKind Kind(AppPath path)
    {
        if (path.FileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return FileKind.Project;
        }

        // MSBuild looks for these names exactly, and the build runs on Linux, where the case of a name matters.
        if (string.Equals(path.FileName, AppPaths.BuildPropsName, StringComparison.Ordinal))
        {
            return FileKind.BuildProps;
        }

        return string.Equals(path.FileName, AppPaths.PackagesPropsName, StringComparison.Ordinal)
            ? FileKind.PackagesProps
            : FileKind.Other;
    }

    // A file that is read again replaces what the earlier read gave.
    private void Add(AppPath path, ProjectFile? file)
    {
        switch (Kind(path), file)
        {
            case (FileKind.Project, null):
                _projects.Remove(path);
                _malformedProjects.Add(path);
                break;
            case (FileKind.Project, { } project):
                _malformedProjects.Remove(path);
                _projects[path] = project;
                break;
            case (FileKind.BuildProps, _):
                _buildProps[path.Directory] = file;
                break;
            case (FileKind.PackagesProps, _):
                _packagesProps[path.Directory] = file;
                break;
        }
    }

    private ProjectDescription Describe(AppPath path, Dictionary<string, AppPath> projectsByPath, WorkBudget budget)
    {
        if (!_projects.TryGetValue(path, out ProjectFile? project))
        {
            return new ProjectDescription.Malformed(path);
        }

        // MSBuild imports Directory.Build.props, then Directory.Packages.props, then the project. It sets every
        // property before it reads an item, so an item gets the values the properties have in the end.
        var buildProps = Nearest(_buildProps, path.Directory);
        ProjectFile?[] files = [buildProps, Nearest(_packagesProps, path.Directory), project];
        var properties = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var packageVersions = new PackageItems();
        var packageReferences = new PackageItems();
        foreach (ProjectFile? file in files)
        {
            if (file is not null && !file.SetProperties(properties, budget))
            {
                return new ProjectDescription.NotRead(path);
            }
        }

        foreach (ProjectFile? file in files)
        {
            if (file is null)
            {
                continue;
            }

            if (
                !packageVersions.Apply(file.PackageVersions, budget)
                || !packageReferences.Apply(file.References.Packages, budget)
            )
            {
                return new ProjectDescription.NotRead(path);
            }
        }

        // Without central package management, NuGet ignores the central versions and VersionOverride. A version
        // that is not known stays so, and does not fall back to another.
        bool central =
            properties.TryGetValue("ManagePackageVersionsCentrally", out string? manage)
            && string.Equals(manage?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        // An imported file can set the properties and central versions that a version is read from.
        bool imports = Array.Exists(files, file => file?.ImportsFiles == true);
        var references = new List<PackageReference>(packageReferences.Included.Count);
        foreach (PackageItems.Entry reference in packageReferences.Included)
        {
            string? declared = null;
            if (!packageReferences.IsUnknown(reference))
            {
                declared = NullIfEmpty(reference.Version);
                if (central)
                {
                    string? direct = NullIfEmpty(reference.VersionOverride) ?? declared;
                    declared = direct ?? packageVersions.Version(reference.Name);
                    if (imports && direct is null)
                    {
                        declared = null;
                    }
                }

                if (imports && declared is not null && declared.AsSpan().IndexOf("$(".AsSpan()) >= 0)
                {
                    declared = null;
                }
            }

            references.Add(
                new PackageReference(reference.Name, NormalizeVersion(ProjectFile.Expand(declared, properties)))
            );
        }

        List<AppPath>? projectReferences = ProjectReferences(
            path,
            project,
            projectsByPath,
            budget,
            out string? librarySource
        );
        return projectReferences is null
            ? new ProjectDescription.NotRead(path)
            : new ProjectDescription.WellFormed(
                path,
                ProjectTargetFramework.Read(
                    properties.TryGetValue("TargetFramework", out string? single) ? single : null,
                    properties.TryGetValue("TargetFrameworks", out string? several) ? several : null
                ),
                AssemblyNameOf(path, properties),
                [.. references],
                [.. projectReferences],
                librarySource,
                project.References,
                buildProps?.References
            );
    }

    // The projects in the repository that a project references, or null when the budget does not cover them, and the
    // first reference out of the app to the libraries' source. A reference that a condition decides is left out, and
    // so is one whose path has a property or a pattern in it, since where it leads is not known here.
    private static List<AppPath>? ProjectReferences(
        AppPath path,
        ProjectFile project,
        Dictionary<string, AppPath> projectsByPath,
        WorkBudget budget,
        out string? librarySource
    )
    {
        librarySource = null;
        var references = new List<AppPath>();
        var seen = new HashSet<AppPath>();
        foreach (ProjectReferenceItems.Item item in project.References.Projects)
        {
            if (!budget.Spend(1 + item.Name.Length))
            {
                return null;
            }

            if (item.Conditional || item.Operation != ProjectReferenceItems.Operation.Include)
            {
                continue;
            }

            foreach (string part in item.Name.Split(';'))
            {
                // A path is resolved only when it is written out, since .. would otherwise take a property away.
                if (IsExpression(part))
                {
                    continue;
                }

                string reference = part.Trim();
                string? resolved = IsRooted(reference) ? null : Resolve(path.Directory, reference);
                if (resolved is null)
                {
                    librarySource ??= IsLibrarySource(reference) ? reference : null;
                }
                else if (projectsByPath.TryGetValue(resolved, out AppPath? referenced) && seen.Add(referenced))
                {
                    references.Add(referenced);
                }
            }
        }

        return references;
    }

    // The path that a project reference leads to, relative to the app's root, or null when it leads out of the app.
    // Projects written on Windows separate the segments with \.
    private static string? Resolve(string directory, string reference)
    {
        var segments = new List<string>();
        if (directory.Length > 0)
        {
            segments.AddRange(directory.Split('/'));
        }

        foreach (string segment in reference.Split('/', '\\'))
        {
            if (segment == "..")
            {
                if (segments.Count == 0)
                {
                    return null;
                }

                segments.RemoveAt(segments.Count - 1);
            }
            else if (segment.Length > 0 && segment != ".")
            {
                segments.Add(segment);
            }
        }

        return string.Join("/", segments);
    }

    // Whether a path is absolute, on Linux or on Windows, and so leads out of the app.
    private static bool IsRooted(string reference) =>
        reference.Length > 0
        && (reference[0] == '/' || reference[0] == '\\' || (reference.Length > 1 && reference[1] == ':'));

    // Whether a reference out of the app is to a project of the libraries' source: a checkout of altinn-studio or of
    // app-lib-dotnet, where Altinn.App.Api and Altinn.App.Core each have a folder of their own.
    private static bool IsLibrarySource(string reference)
    {
        string[] segments = reference.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        int folder = segments.Length - 2;
        if (
            folder < 1
            || !(
                string.Equals(segments[folder], FormsAppLibrary.ApiPackageName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(segments[folder], FormsAppLibrary.CorePackageName, StringComparison.OrdinalIgnoreCase)
            )
            || !string.Equals(segments[folder + 1], segments[folder] + ".csproj", StringComparison.OrdinalIgnoreCase)
        )
        {
            return false;
        }

        for (int i = 0; i < folder; i++)
        {
            if (
                string.Equals(segments[i], "altinn-studio", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segments[i], "app-lib-dotnet", StringComparison.OrdinalIgnoreCase)
            )
            {
                return true;
            }
        }

        return false;
    }

    // MSBuild names the assembly after the project when AssemblyName is empty.
    private static string AssemblyNameOf(AppPath path, Dictionary<string, string?> properties)
    {
        if (properties.TryGetValue("AssemblyName", out string? value) && value?.Trim() is { Length: > 0 } name)
        {
            return name;
        }

        string file = path.FileName;
        int dot = file.LastIndexOf('.');
        return dot > 0 ? file.Substring(0, dot) : file;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    // Whether MSBuild expands the text, as a property, an item list, metadata or a pattern over files.
    private static bool IsExpression(string value) => value.AsSpan().IndexOfAny("*?@$%".AsSpan()) >= 0;

    // The items of one kind that the files include, in the order they are first included. The version of an item is
    // known only when one element names it, an Include without a condition. What an Update, a Remove, a second
    // Include or a condition leaves is for MSBuild and NuGet to say, so it is unknown here.
    private sealed class PackageItems
    {
        private readonly Dictionary<string, Entry> _byName = new(StringComparer.OrdinalIgnoreCase);

        // The items included before this many were have a version that is not known.
        private int _unknownBefore;

        public List<Entry> Included { get; } = [];

        public bool IsUnknown(Entry entry) => entry.IsUnknown || entry.Number < _unknownBefore;

        // The version of a package, or null when it has none or it is not known.
        public string? Version(string name) =>
            _byName.TryGetValue(name, out Entry? entry) && entry.Number >= 0 && !IsUnknown(entry)
                ? NullIfEmpty(entry.Version)
                : null;

        // Applies the elements in order, or returns false when the budget does not cover them. An element lists
        // up to as many names as it has characters, so those are what it costs.
        public bool Apply(IReadOnlyList<ProjectReferenceItems.Item> items, WorkBudget budget)
        {
            foreach (ProjectReferenceItems.Item item in items)
            {
                if (!budget.Spend(1 + item.Name.Length))
                {
                    return false;
                }

                Apply(item);
            }

            return true;
        }

        private void Apply(ProjectReferenceItems.Item item)
        {
            // An element names one package, several with ; between them, or a pattern such as @(PackageReference).
            // What a pattern matches is not known here, so it leaves the version of every item so far unknown.
            if (IsExpression(item.Name))
            {
                if (item.Operation != ProjectReferenceItems.Operation.Include)
                {
                    _unknownBefore = Included.Count;
                }

                return;
            }

            foreach (string part in item.Name.Split(';'))
            {
                string name = part.Trim();
                if (name.Length > 0)
                {
                    Apply(item, name);
                }
            }
        }

        private void Apply(ProjectReferenceItems.Item item, string name)
        {
            bool include = item.Operation == ProjectReferenceItems.Operation.Include;
            if (_byName.TryGetValue(name, out Entry? entry))
            {
                entry.IsUnknown = true;
            }
            else
            {
                entry = new Entry(name, item.Version, item.VersionOverride)
                {
                    IsUnknown = !include || item.Conditional,
                };
                _byName[name] = entry;
            }

            if (include && entry.Number < 0)
            {
                entry.Number = Included.Count;
                Included.Add(entry);
            }
        }

        public sealed class Entry(string name, string? version, string? versionOverride)
        {
            public string Name { get; } = name;

            public string? Version { get; } = version;

            public string? VersionOverride { get; } = versionOverride;

            public bool IsUnknown { get; set; }

            // How many items were included before this one, or -1 while no element has included it.
            public int Number { get; set; } = -1;
        }
    }

    // App/App.csproj is what the app template creates and its Dockerfile publishes. An app that has renamed it has one
    // project in App. Failing both, the only project in the repository is the one that is built.
    private static AppPath? FindAppProject(List<AppPath> projects)
    {
        AppPath? onlyInAppFolder = null;
        int inAppFolder = 0;
        foreach (AppPath project in projects)
        {
            if (project.Equals(AppPaths.Project, StringComparison.OrdinalIgnoreCase))
            {
                return project;
            }

            if (string.Equals(project.Directory, AppPaths.App, StringComparison.OrdinalIgnoreCase))
            {
                onlyInAppFolder = project;
                inAppFolder++;
            }
        }

        if (inAppFolder == 1)
        {
            return onlyInAppFolder;
        }

        return inAppFolder == 0 && projects.Count == 1 ? projects[0] : null;
    }

    // The Altinn.App reference of the app's project, or else of the nearest projects it references, also through
    // other projects. Nearest projects whose versions give different versions disagree: NuGet takes the highest of them,
    // and which one that is depends on which versions exist. A reference to the libraries' source among the nearest
    // projects is the source the app builds the libraries from, whatever packages they reference.
    private static (PackageReference? Reference, bool Disagree, string? Source) FindLibraryReference(
        ProjectDescription? appProject,
        Dictionary<AppPath, ProjectDescription> projects
    )
    {
        if (appProject is null)
        {
            return (null, false, null);
        }

        var seen = new HashSet<AppPath> { appProject.Path };
        List<ProjectDescription> level = [appProject];
        while (level.Count > 0)
        {
            var found = new List<PackageReference>();
            var next = new List<ProjectDescription>();
            string? source = null;
            foreach (ProjectDescription project in level)
            {
                if (FindLibraryReference(project) is { } reference)
                {
                    found.Add(reference);
                }

                if (project is not ProjectDescription.WellFormed wellFormed)
                {
                    continue;
                }

                source ??= wellFormed.LibrarySourceReference;

                foreach (AppPath path in wellFormed.ProjectReferences)
                {
                    if (seen.Add(path) && projects.TryGetValue(path, out ProjectDescription? referenced))
                    {
                        next.Add(referenced);
                    }
                }
            }

            if (source is not null)
            {
                return (null, false, source);
            }

            if (found.Count > 0)
            {
                string? version = found[0].Version;
                return (found[0], found.Exists(r => !SameVersions(r.Version, version)), null);
            }

            level = next;
        }

        return (null, false, null);
    }

    // Whether two versions give the same versions, however they are written, as 9.0 and [9.0.0] do.
    private static bool SameVersions(string? left, string? right) =>
        string.Equals(left, right, StringComparison.Ordinal)
        || (PackageVersionRange.Read(left) is { } l && PackageVersionRange.Read(right) is { } r && l.IsSameAs(r));

    private static bool AnyReferencesTheLibrary(ProjectDescription[] projects)
    {
        foreach (ProjectDescription project in projects)
        {
            if (FindLibraryReference(project) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static PackageReference? FindLibraryReference(ProjectDescription project)
    {
        if (project is not ProjectDescription.WellFormed wellFormed)
        {
            return null;
        }

        foreach (string name in FormsAppLibrary.PackageNames)
        {
            foreach (PackageReference reference in wellFormed.PackageReferences)
            {
                if (string.Equals(reference.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return reference with { Name = name };
                }
            }
        }

        return null;
    }

    private static string? NormalizeVersion(string? version)
    {
        string? trimmed = version?.Trim();
        return trimmed is null || trimmed.Length == 0 ? null : trimmed;
    }

    // The file of the nearest directory that has one, which is null when that file is malformed.
    private static ProjectFile? Nearest(Dictionary<string, ProjectFile?> files, string directory)
    {
        while (true)
        {
            if (files.TryGetValue(directory, out ProjectFile? file))
            {
                return file;
            }

            if (directory.Length == 0)
            {
                return null;
            }

            int slash = directory.LastIndexOf('/');
            directory = slash < 0 ? string.Empty : directory.Substring(0, slash);
        }
    }
}
