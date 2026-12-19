using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Where the local Altinn Studio project files sit relative to the app being upgraded, when the caller asked to
/// replace package references with project references into a Studio checkout. Found out from the file system before
/// migrations run, so that migrations stay pure.
/// </summary>
internal abstract record StudioProjects
{
    private StudioProjects() { }

    /// <summary>No Studio root path was given.</summary>
    public sealed record RootRequired : StudioProjects;

    /// <summary>The Studio root path has no <c>src/App</c> folder.</summary>
    public sealed record MissingAppFolder(string StudioRoot) : StudioProjects;

    /// <summary>The app folder is not inside the Studio root.</summary>
    public sealed record OutsideRoot(string StudioRoot) : StudioProjects;

    /// <summary>
    /// The Studio root contains the app. Each entry maps a convertible package ID to its project file in the Studio
    /// checkout, with the path relative to the app project's folder when the file exists on disk.
    /// </summary>
    public sealed record Ready(string StudioRoot, ValueList<StudioProjectTarget> Targets) : StudioProjects;

    /// <summary>The packages that can be replaced with local Studio project references, in declaration order.</summary>
    internal static readonly (string PackageId, string[] RelativePath)[] ConvertiblePackages =
    [
        (
            FormsAppLibrary.CorePackageName,
            ["src", "App", "backend", "src", "Altinn.App.Core", "Altinn.App.Core.csproj"]
        ),
        (FormsAppLibrary.ApiPackageName, ["src", "App", "backend", "src", "Altinn.App.Api", "Altinn.App.Api.csproj"]),
        (
            "Altinn.App.Clients.Fiks",
            ["src", "App", "backend", "src", "Altinn.App.Clients.Fiks", "Altinn.App.Clients.Fiks.csproj"]
        ),
        ("Altinn.Codelists", ["src", "App", "codelists", "src", "Altinn.Codelists", "Altinn.Codelists.csproj"]),
        (
            "Altinn.FileAnalyzers",
            ["src", "App", "fileanalyzers", "src", "Altinn.FileAnalyzers", "Altinn.FileAnalyzers.csproj"]
        ),
    ];

    /// <summary>
    /// Inspects <paramref name="studioRoot"/> and <paramref name="appFolder"/> on the file system and returns the
    /// plain values the project migration needs.
    /// </summary>
    public static StudioProjects Inspect(string? studioRoot, string appFolder)
    {
        if (string.IsNullOrWhiteSpace(studioRoot))
            return new RootRequired();

        var fullRoot = Path.GetFullPath(studioRoot);
        if (!Directory.Exists(Path.Combine(fullRoot, "src", "App")))
            return new MissingAppFolder(fullRoot);

        var fullApp = Path.GetFullPath(appFolder);
        if (!IsSubPathOf(fullRoot, fullApp))
            return new OutsideRoot(fullRoot);

        // Relative references must resolve from the app's project directory in the real checkout.
        var projectDir = Path.GetDirectoryName(Path.Combine(fullApp, AppPaths.Project)) ?? fullApp;
        var targets = new List<StudioProjectTarget>(ConvertiblePackages.Length);
        foreach (var (packageId, segments) in ConvertiblePackages)
        {
            var projectPath = Path.Combine(fullRoot, Path.Combine(segments));
            var relativePath = File.Exists(projectPath) ? Path.GetRelativePath(projectDir, projectPath) : null;
            targets.Add(new StudioProjectTarget(packageId, projectPath, relativePath));
        }

        return new Ready(fullRoot, [.. targets]);
    }

    // After conversion the API project can be outside the app snapshot, so there is no package version to infer from.
    public static bool ReferencesApi(AppDescription app, string? studioRoot, string appFolder)
    {
        if (
            app.AppProject is not ProjectDescription.WellFormed project
            || !project.Path.Equals(AppPaths.Project, StringComparison.OrdinalIgnoreCase)
            || project.Declarations.Packages.Any(item => FormsAppLibrary.FindName(item.Name) is not null)
            || Inspect(studioRoot, appFolder) is not Ready ready
        )
            return false;

        var api = ready.Targets.Single(target => target.PackageId == FormsAppLibrary.ApiPackageName);
        return api.RelativePath is { } path
            && project.Declarations.Projects.Any(item =>
                item.Operation == ProjectReferenceItems.Operation.Include
                && !item.Conditional
                && item.Name.Replace('\\', '/') == path.Replace('\\', '/')
            );
    }

    /// <summary>
    /// Reads a parent <c>Directory.Build.props</c> within the enclosing Studio root or Git repository when the app
    /// folder itself has none (such as in-repo Studio test apps under <c>src/test/apps/</c>).
    /// </summary>
    public static ProjectReferenceItems? FindParentBuildProps(string appFolder, string? studioRoot = null)
    {
        var fullApp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appFolder));
        if (
            File.Exists(Path.Combine(fullApp, AppPaths.App, AppPaths.BuildPropsName))
            || File.Exists(Path.Combine(fullApp, AppPaths.BuildPropsName))
        )
            return null;

        var stopAt = ResolveParentBoundary(fullApp, studioRoot);
        if (stopAt is null)
            return null;

        for (
            var dir = Path.GetDirectoryName(fullApp);
            dir is not null && IsWithinBoundary(dir, stopAt);
            dir = Path.GetDirectoryName(dir)
        )
        {
            var candidate = Path.Combine(dir, AppPaths.BuildPropsName);
            if (File.Exists(candidate))
                return TryParseBuildProps(candidate);
            if (string.Equals(Path.TrimEndingDirectorySeparator(dir), stopAt, StringComparison.Ordinal))
                break;
        }

        return null;
    }

    private static string? ResolveParentBoundary(string normalizedApp, string? studioRoot)
    {
        if (!string.IsNullOrWhiteSpace(studioRoot))
        {
            var normalizedStudio = Path.TrimEndingDirectorySeparator(Path.GetFullPath(studioRoot));
            if (IsWithinBoundary(normalizedApp, normalizedStudio))
                return normalizedStudio;
        }

        for (var dir = Path.GetDirectoryName(normalizedApp); dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var gitPath = Path.Combine(dir, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath))
                return Path.TrimEndingDirectorySeparator(dir);
        }

        return null;
    }

    private static bool IsSubPathOf(string parentPath, string childPath)
    {
        var relative = Path.GetRelativePath(parentPath, childPath);
        return relative == "."
            || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }

    private static bool IsWithinBoundary(string directory, string boundary)
    {
        var normalized = Path.TrimEndingDirectorySeparator(directory);
        return string.Equals(normalized, boundary, StringComparison.Ordinal)
            || normalized.StartsWith(boundary + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static ProjectReferenceItems? TryParseBuildProps(string path)
    {
        try
        {
            return ProjectReferenceItems.TryParse(File.ReadAllBytes(path), out var items) ? items : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>One convertible Studio package and where its project file sits in a Studio checkout.</summary>
/// <param name="PackageId">The NuGet package ID to replace.</param>
/// <param name="ProjectPath">The full path of the Studio project file, named when it is missing.</param>
/// <param name="RelativePath">
/// The path of the Studio project file relative to the app project's folder, or <c>null</c> when the project file
/// does not exist.
/// </param>
internal sealed record StudioProjectTarget(string PackageId, string ProjectPath, string? RelativePath);
