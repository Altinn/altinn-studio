using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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
/// since the app's project may get it through a library project of its own. When those projects reference different
/// versions, which one the app gets is NuGet's to say. A version that comes from a property or a central version is
/// not known when a file it is read from imports another. A project that the app's project does not reference, such
/// as its tests, says that the app is a forms app but not which generation it is written for.
/// <para>
/// An app can build the libraries from their source instead: its project, or one it references, has a
/// <c>ProjectReference</c> to <see cref="FormsAppLibrary.LibraryProjectNames">Altinn.App.Api.csproj or
/// Altinn.App.Core.csproj</see>, itself or through the nearest <c>Directory.Build.props</c>. The libraries declare the
/// runtime version they implement in <see cref="RuntimeVersionProperty"/>, which the reader reads from the referenced
/// project and its nearest <c>Directory.Build.props</c>. Those files are usually outside the app's folder, in the
/// checkout that holds it, so a reader that is told how far up the checkout goes asks for them with
/// <see cref="NeedsOutside"/>, and so for the <c>Directory.Build.props</c> above the app's folder.
/// </para>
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

    /// <summary>
    /// The MSBuild property in which the Altinn.App libraries' source declares the runtime version it implements, such
    /// as <c>9</c>.
    /// </summary>
    public const string RuntimeVersionProperty = "AltinnRuntimeVersion";

    // The version the libraries' source builds when no release tag says otherwise, whose major is theirs.
    private const string DefaultVersionProperty = "PackageDefaultBaseVersion";

    private readonly int _foldersAbove;
    private readonly HashSet<string> _askedOutside = new(StringComparer.Ordinal);

    // Projects outside the app's folder, by their path from the app's root. A malformed file is null.
    private readonly Dictionary<string, ProjectFile?> _outsideProjects = new(StringComparer.Ordinal);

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

    /// <summary>
    /// Where the files it may need are, as patterns in which <c>*</c> stands for any part of one name and <c>**</c> for
    /// any number of folders, such as <c>**/*.csproj</c>. <see cref="Needs"/> asks for no file that none of them
    /// matches when case is ignored.
    /// </summary>
    public static IReadOnlyList<string> FilePatterns { get; } =
    [
        .. DockerfilePaths,
        AppPaths.Spec,
        "**/" + ExportAttributeUse.FileName,
        "**/*.csproj",
        "**/" + AppPaths.BuildPropsName,
        "**/" + AppPaths.PackagesPropsName,
        AppPaths.Index,
        AppPaths.Ui + "/*/" + AppPaths.TaskSettingsFileName,
    ];

    /// <summary>A reader of an app's files.</summary>
    /// <param name="foldersAbove">
    /// How many folders above the app's root the checkout that holds the app goes, so that <see cref="NeedsOutside"/>
    /// may ask for files up to there. With 0, the default, the reader reads only the app's own files.
    /// </param>
    public AppDescriptionReader(int foldersAbove = 0)
    {
        if (foldersAbove < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(foldersAbove), foldersAbove, "A count of folders.");
        }

        _foldersAbove = foldersAbove;
    }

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

    /// <summary>Describes the app whose files are at the paths, from the content of those it <see cref="Needs"/>.</summary>
    /// <param name="paths">The path of every file of the app.</param>
    /// <param name="content">The content of the file at a path, as UTF-8 bytes.</param>
    /// <param name="foldersAbove">How many folders above the app's root its checkout goes, as the constructor takes it.</param>
    /// <param name="outside">
    /// The content of a file outside the app's folder that <see cref="NeedsOutside"/> asks for, or <c>null</c> when the
    /// checkout has no such file. Without it the reader reads only the app's own files.
    /// </param>
    public static AppDescription Describe(
        IEnumerable<AppPath> paths,
        Func<AppPath, ReadOnlyMemory<byte>> content,
        int foldersAbove = 0,
        Func<OutsidePath, byte[]?>? outside = null
    )
    {
        var reader = new AppDescriptionReader(outside is null ? 0 : foldersAbove);
        foreach (AppPath path in paths)
        {
            if (reader.Needs(path))
            {
                reader.Read(path, content(path));
            }
        }

        if (outside is not null)
        {
            reader.ReadOutside(outside);
        }

        return reader.Build();
    }

    /// <summary>
    /// The files outside the app's folder, up to the checkout's root, that the files read so far lead to and that the
    /// reader has not asked for before: the <c>Directory.Build.props</c> of each folder above the app, a project of the
    /// libraries' source that the app references, and the <c>Directory.Build.props</c> of each folder that holds that
    /// project. Ask after every file of the app's own is read, and again after the files it names are read, until it
    /// names none. A file that is not in the checkout is not read.
    /// </summary>
    public IReadOnlyList<OutsidePath> NeedsOutside()
    {
        var wanted = new List<OutsidePath>();
        string folder = string.Empty;
        for (int up = 1; up <= _foldersAbove; up++)
        {
            folder = up == 1 ? ".." : folder + "/..";
            AskOutside(folder + "/" + AppPaths.BuildPropsName, wanted);
        }

        // Which projects the app references is known once the Directory.Build.props above it are read.
        if (wanted.Count > 0)
        {
            return wanted;
        }

        DescribedProjects described = DescribeProjects();
        foreach (string project in LibraryProjects(described.AppProject, described.ByPath))
        {
            if (!AskOutside(project, wanted))
            {
                continue;
            }

            for (string? directory = DirectoryOf(project); directory is not null; directory = ParentOf(directory))
            {
                AskOutside(directory + "/" + AppPaths.BuildPropsName, wanted);
            }
        }

        return wanted;
    }

    /// <summary>Reads a file that <see cref="NeedsOutside"/> asked for, as UTF-8 bytes valid only during the call.</summary>
    public void Read(OutsidePath path, ReadOnlyMemory<byte> content)
    {
        ProjectFile? file = ProjectFile.TryParse(content, out ProjectFile? parsed) ? parsed : null;
        switch (Kind(path.Down))
        {
            case FileKind.BuildProps:
                _buildProps[DirectoryOf(path.Value)] = file;
                break;
            case FileKind.Project:
                _outsideProjects[path.Value] = file;
                break;
        }
    }

    /// <summary>
    /// Reads the files outside the app's folder that <see cref="NeedsOutside"/> asks for, for as long as it asks.
    /// </summary>
    /// <param name="content">
    /// The content of a file as UTF-8 bytes, or <c>null</c> when the checkout has no such file.
    /// </param>
    public void ReadOutside(Func<OutsidePath, byte[]?> content)
    {
        for (IReadOnlyList<OutsidePath> wanted = NeedsOutside(); wanted.Count > 0; wanted = NeedsOutside())
        {
            foreach (OutsidePath path in wanted)
            {
                if (content(path) is { } bytes)
                {
                    Read(path, bytes);
                }
            }
        }
    }

    // Asks for a file outside the app's folder, unless it was asked for before. Returns false for a path inside the
    // app's folder or above the checkout's root.
    private bool AskOutside(string path, List<OutsidePath> wanted)
    {
        if (!TryOutside(path, out OutsidePath? outside))
        {
            return false;
        }

        if (_askedOutside.Add(outside.Value))
        {
            wanted.Add(outside);
        }

        return true;
    }

    private bool TryOutside(string path, [NotNullWhen(true)] out OutsidePath? outside)
    {
        outside = null;
        int up = 0;
        int start = 0;
        while (string.CompareOrdinal(path, start, "../", 0, 3) == 0)
        {
            up++;
            start += 3;
        }

        if (up == 0 || up > _foldersAbove || !AppPath.TryParse(path.Substring(start), out AppPath? down))
        {
            return false;
        }

        outside = new OutsidePath(up, down);
        return true;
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

    // Every project of the app, described, with what describing them left of the budget.
    private sealed record DescribedProjects(
        ProjectDescription? AppProject,
        ProjectDescription[] All,
        Dictionary<AppPath, ProjectDescription> ByPath,
        WorkBudget Budget
    );

    private DescribedProjects DescribeProjects()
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

        return new DescribedProjects(
            appProjectPath is null ? null : described[appProjectPath],
            projects,
            described,
            budget
        );
    }

    private AppDescription Describe()
    {
        DescribedProjects describedProjects = DescribeProjects();
        ProjectDescription? appProject = describedProjects.AppProject;
        ProjectDescription[] projects = describedProjects.All;
        Dictionary<AppPath, ProjectDescription> described = describedProjects.ByPath;
        ValueList<ProjectDescription> all = [.. projects];
        (PackageReference? reference, bool disagree) = FindLibraryReference(appProject, described);
        FormsAppLibrary? package = null;
        _ = reference is not null && !disagree && FormsAppLibrary.TryParse(reference, out package);
        AppFrontendVersion? frontend = _frontendVersion;
        bool frontendOfV8 = frontend is { Major: <= AppDescription.FormsApp.LastV8FrontendMajor };

        // The package says which generation the app is written for. A page that loads an app frontend of v8
        // contradicts a package of v9, and is the proof of v8 when the repository has no reference to Altinn.App at
        // all.
        AppSpecFile spec = _specFile;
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

        if (FindLibrarySource(appProject, described, describedProjects.Budget) is { } source)
        {
            return new AppDescription.FormsApp.LibrarySource(
                appProject,
                all,
                frontend,
                spec,
                source.Projects,
                source.RuntimeVersion,
                source.LibraryMajor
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

        List<AppPath>? projectReferences = ProjectReferences(path, project, projectsByPath, budget);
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
                project.References,
                buildProps?.References
            );
    }

    // The projects in the repository that a project references, or null when the budget does not cover them. A
    // reference that a condition decides is left out, and so is one whose path has a property or a pattern in it,
    // since where it leads is not known here.
    private static List<AppPath>? ProjectReferences(
        AppPath path,
        ProjectFile project,
        Dictionary<string, AppPath> projectsByPath,
        WorkBudget budget
    )
    {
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
                if (
                    !IsExpression(part)
                    && Resolve(path.Directory, part.Trim(), foldersAbove: 0) is { } resolved
                    && projectsByPath.TryGetValue(resolved, out AppPath? referenced)
                    && seen.Add(referenced)
                )
                {
                    references.Add(referenced);
                }
            }
        }

        return references;
    }

    // The path of the file that a reference leads to from a folder, relative to the app's root, with a .. for each
    // folder above it, or null when it leads more than so many folders above the app's root or to no file. Projects
    // written on Windows separate the segments with \.
    private static string? Resolve(string directory, string reference, int foldersAbove)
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
                if (segments.Count > 0 && segments[segments.Count - 1] != "..")
                {
                    segments.RemoveAt(segments.Count - 1);
                }
                else
                {
                    segments.Add("..");
                }
            }
            else if (segment.Length > 0 && segment != ".")
            {
                segments.Add(segment);
            }
        }

        int up = 0;
        while (up < segments.Count && segments[up] == "..")
        {
            up++;
        }

        return up > foldersAbove || up == segments.Count || !AppPaths.IsRelative(string.Join("/", segments.Skip(up)))
            ? null
            : string.Join("/", segments);
    }

    // The folder of a path from the app's root, which is empty for the root itself.
    private static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path.Substring(0, slash);
    }

    // The folder above a folder, as a path from the app's root, or null above the checkout's root.
    private string? ParentOf(string directory)
    {
        if (directory.Length == 0)
        {
            return _foldersAbove > 0 ? ".." : null;
        }

        int slash = directory.LastIndexOf('/');
        if (string.CompareOrdinal(directory, slash + 1, "..", 0, int.MaxValue) == 0)
        {
            // A folder above the app's root is all .., three characters each but the last.
            return (directory.Length + 1) / 3 < _foldersAbove ? directory + "/.." : null;
        }

        return slash < 0 ? string.Empty : directory.Substring(0, slash);
    }

    // The projects of the libraries' source that the app's project references, or else the nearest projects it
    // references, as the search for the library's package goes. A project references them in its own file or in the
    // nearest Directory.Build.props, as the in-repo test apps do.
    private List<string> LibraryProjects(
        ProjectDescription? appProject,
        Dictionary<AppPath, ProjectDescription> projects
    )
    {
        if (appProject is null)
        {
            return [];
        }

        var seen = new HashSet<AppPath> { appProject.Path };
        List<ProjectDescription> level = [appProject];
        while (level.Count > 0)
        {
            var found = new List<string>();
            var next = new List<ProjectDescription>();
            foreach (ProjectDescription project in level)
            {
                if (project is not ProjectDescription.WellFormed wellFormed)
                {
                    continue;
                }

                AddLibraryProjects(wellFormed.Path, found);
                foreach (AppPath path in wellFormed.ProjectReferences)
                {
                    if (seen.Add(path) && projects.TryGetValue(path, out ProjectDescription? referenced))
                    {
                        next.Add(referenced);
                    }
                }
            }

            if (found.Count > 0)
            {
                return found;
            }

            level = next;
        }

        return [];
    }

    private void AddLibraryProjects(AppPath path, List<string> found)
    {
        if (!_projects.TryGetValue(path, out ProjectFile? project))
        {
            return;
        }

        (string? propsDirectory, ProjectFile? buildProps) = NearestIn(_buildProps, path.Directory);
        Add(project.References, path.Directory);
        if (buildProps is not null && propsDirectory is not null)
        {
            Add(buildProps.References, propsDirectory);
        }

        void Add(ProjectReferenceItems references, string declaredIn)
        {
            foreach (ProjectReferenceItems.Item item in references.Projects)
            {
                if (item.Conditional || item.Operation != ProjectReferenceItems.Operation.Include)
                {
                    continue;
                }

                foreach (string part in item.Name.Split(';'))
                {
                    if (
                        ResolveProjectReference(part.Trim(), declaredIn, path.Directory) is { } resolved
                        && FormsAppLibrary.IsLibraryProject(FileNameOf(resolved))
                        && !found.Contains(resolved)
                    )
                    {
                        found.Add(resolved);
                    }
                }
            }
        }
    }

    private static string FileNameOf(string path) => path.Substring(path.LastIndexOf('/') + 1);

    // Where a project reference leads: from the project's folder, or from the folder of the file that declares it when
    // it starts with $(MSBuildThisFileDirectory), which MSBuild ends with a separator. Any other expression leads to
    // what only MSBuild knows.
    private string? ResolveProjectReference(string reference, string declaredIn, string projectDirectory)
    {
        const string thisFileDirectory = "$(MSBuildThisFileDirectory)";
        const string projectDirectoryProperty = "$(MSBuildProjectDirectory)";
        string from = projectDirectory;
        string rest = reference;
        if (reference.StartsWith(thisFileDirectory, StringComparison.OrdinalIgnoreCase))
        {
            from = declaredIn;
            rest = reference.Substring(thisFileDirectory.Length);
        }
        else if (
            reference.StartsWith(projectDirectoryProperty, StringComparison.OrdinalIgnoreCase)
            && reference.Length > projectDirectoryProperty.Length
            && reference[projectDirectoryProperty.Length] is '/' or '\\'
        )
        {
            rest = reference.Substring(projectDirectoryProperty.Length);
        }

        return IsExpression(rest) ? null : Resolve(from, rest, _foldersAbove);
    }

    // What the projects of the libraries' source that the app references declare. Each has to declare the same runtime
    // version, from files the reader was given.
    private LibrarySourceFound? FindLibrarySource(
        ProjectDescription? appProject,
        Dictionary<AppPath, ProjectDescription> projects,
        WorkBudget budget
    )
    {
        List<string> found = LibraryProjects(appProject, projects);
        (RuntimeVersion Version, int? Major)? first = null;
        foreach (string project in found)
        {
            if (Declaration(project, budget) is not { } declared || (first is { } seen && seen != declared))
            {
                return null;
            }

            first = declared;
        }

        return first is { } declaration
            ? new LibrarySourceFound([.. found], declaration.Version, declaration.Major)
            : null;
    }

    private sealed record LibrarySourceFound(
        ValueList<string> Projects,
        RuntimeVersion RuntimeVersion,
        int? LibraryMajor
    );

    // The runtime version a project of the libraries' source declares, from its nearest Directory.Build.props and the
    // project itself, as MSBuild sets them, and the major of the version it builds when that is set too.
    private (RuntimeVersion Version, int? Major)? Declaration(string path, WorkBudget budget)
    {
        ProjectFile? project =
            AppPath.TryParse(path, out AppPath? inside)
                ? (_projects.TryGetValue(inside, out ProjectFile? own) ? own : null)
            : _outsideProjects.TryGetValue(path, out ProjectFile? outside) ? outside
            : null;
        if (project is null)
        {
            return null;
        }

        var properties = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (ProjectFile? file in new[] { Nearest(_buildProps, DirectoryOf(path)), project })
        {
            if (file is not null && !file.SetProperties(properties, budget))
            {
                return null;
            }
        }

        if (
            !properties.TryGetValue(RuntimeVersionProperty, out string? declared)
            || !RuntimeVersion.TryParse(declared?.Trim(), out RuntimeVersion version)
        )
        {
            return null;
        }

        int? major =
            properties.TryGetValue(DefaultVersionProperty, out string? value)
            && SemanticVersion.TryParse(value?.Trim(), out SemanticVersion? semantic)
                ? semantic.Major
                : null;
        return (version, major);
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
    // and which one that is depends on which versions exist.
    private static (PackageReference? Reference, bool Disagree) FindLibraryReference(
        ProjectDescription? appProject,
        Dictionary<AppPath, ProjectDescription> projects
    )
    {
        if (appProject is null)
        {
            return (null, false);
        }

        var seen = new HashSet<AppPath> { appProject.Path };
        List<ProjectDescription> level = [appProject];
        while (level.Count > 0)
        {
            var found = new List<PackageReference>();
            var next = new List<ProjectDescription>();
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

                foreach (AppPath path in wellFormed.ProjectReferences)
                {
                    if (seen.Add(path) && projects.TryGetValue(path, out ProjectDescription? referenced))
                    {
                        next.Add(referenced);
                    }
                }
            }

            if (found.Count > 0)
            {
                string? version = found[0].Version;
                return (found[0], found.Exists(r => !SameVersions(r.Version, version)));
            }

            level = next;
        }

        return (null, false);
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
    private ProjectFile? Nearest(Dictionary<string, ProjectFile?> files, string directory) =>
        NearestIn(files, directory).File;

    // The nearest directory that has a file, up to the checkout's root, and its file.
    private (string? Directory, ProjectFile? File) NearestIn(Dictionary<string, ProjectFile?> files, string directory)
    {
        for (string? current = directory; current is not null; current = ParentOf(current))
        {
            if (files.TryGetValue(current, out ProjectFile? file))
            {
                return (current, file);
            }
        }

        return (null, null);
    }
}
