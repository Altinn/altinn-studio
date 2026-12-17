using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

internal sealed record PackageRemoval(string Id, string Name, string PackageId, string Reason)
{
    public bool Write(ProjectFileWriter writer) => writer.RemovePackageReference(PackageId);
}

internal sealed record PackageMove(string Id, string From, string To)
{
    public void Write(ProjectFileWriter writer) => writer.SetPackageReferenceVersion(Id, To);
}

internal sealed record RestoredPlan(
    AppSnapshot Source,
    ProjectFile Project,
    RestoreResult Result,
    ValueList<FileWrite> LockFiles
);

internal sealed record V9Packages(
    V9Framework? Framework,
    NuGetVersion? LibraryVersion,
    ValueList<string> MissingLibraries,
    ValueList<PackageMove> LibraryMoves,
    ValueList<PackageChoice> OtherPackages,
    IReadOnlyDictionary<string, NuGetVersion> Minimums,
    RestoredPlan? Restored = null
)
{
    public const string Id = "project.packages";

    // These references go away even when the app uses local Studio projects and never asks NuGet for versions.
    public static readonly ValueList<PackageRemoval> Removals =
    [
        new PackageRemoval(
            "project.swashbuckle",
            "Swashbuckle package",
            "Swashbuckle.AspNetCore",
            "Altinn.App.Api brings it in v9, at the version it needs."
        ),
        new PackageRemoval(
            "project.loggingDebug",
            "Logging.Debug package",
            "Microsoft.Extensions.Logging.Debug",
            "The framework v9 runs on has the debug logger, and the package's own does not build beside it."
        ),
    ];

    /// <summary>The two packages of the app library, which an app moves together.</summary>
    public static readonly ValueList<string> AppLibrary =
    [
        FormsAppLibrary.ApiPackageName,
        FormsAppLibrary.CorePackageName,
    ];

    /// <summary>The first version of v9 that an app can be moved to.</summary>
    public static readonly NuGetVersion First = NuGetVersion.Parse("9.0.0-preview.18");

    public static readonly Derived<V9Packages> Value = Derived.InIsolatedFolder<V9Packages>(
        Id,
        "Package versions",
        IsRestoreInput,
        Read
    );

    internal static bool IsRestoreInput(AppPath path)
    {
        var name = path.FileName;
        return name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".config", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".rsp", StringComparison.OrdinalIgnoreCase)
            || name.Equals("global.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a package ID is one of the two packages of the app library.</summary>
    public static bool IsAppLibrary(string id) =>
        AppLibrary.Any(library => string.Equals(library, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The version of the app library to move to: the newest listed for both packages in v9, a release before a
    /// prerelease. <c>null</c> when the sources have none, or one of the packages is not known.
    /// </summary>
    public static NuGetVersion? Target(PublishedPackages packages)
    {
        IEnumerable<NuGetVersion>? shared = null;
        foreach (var id in AppLibrary)
        {
            if (packages.Find(id) is not { } package)
                return null;
            var versions = package.Versions.Where(version => version.Listed).Select(version => version.Version);
            shared = shared is null ? versions : shared.Intersect(versions);
        }

        return (shared ?? [])
            .Where(version => version.Major == First.Major && version >= First)
            .OrderBy(version => version.IsPrerelease)
            .ThenByDescending(version => version)
            .FirstOrDefault();
    }

    // Keep one shortest path from the app's other references. Ignore the old library's dependency tree
    // unless another direct reference itself asked for the missing package.
    internal static IEnumerable<Finding> LostDependencies(
        PackageUsage original,
        ResolvedPackages after,
        AppPath project,
        CancellationToken token = default
    )
    {
        var before = original.Graph;
        var seen = Removals
            .Select(removal => removal.PackageId)
            .Concat(AppLibrary)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retired = before.ReachableFrom(seen);
        var queue = new Queue<(string Id, string Path)>();
        foreach (var id in before.Direct.Order(StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Add(id))
                queue.Enqueue((id, id));
        }

        var candidates = new List<(string Id, string Path)>();
        while (queue.TryDequeue(out var parent))
        {
            if (!before.Dependencies.TryGetValue(parent.Id, out var children))
                continue;
            foreach (var id in children.Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!seen.Add(id) || !before.Dependencies.ContainsKey(id))
                    continue;
                queue.Enqueue((id, $"{parent.Path} -> {id}"));
                // A package the result still has keeps its assemblies, even under a new file name.
                if (
                    after.Dependencies.ContainsKey(id)
                    || after.ProvidedByFramework.Contains(id)
                    || (retired.Contains(id) && !before.Direct.Contains(parent.Id))
                )
                    continue;

                candidates.Add((id, parent.Path));
            }
        }

        if (candidates.Count == 0)
            yield break;

        var candidateSet = candidates.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedAssemblies = original.FindUsedAssemblies(candidateSet, after.CompileAssemblies, token);
        foreach (var (id, parentPath) in candidates)
        {
            if (!usedAssemblies.Contains(id))
                continue;

            var missing = usedAssemblies[id]
                .Where(file => !after.CompileAssemblies.Contains(file))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (missing.Length > 0)
                yield return Finding.Warning(
                    "project.lostDependency",
                    $"{project} no longer gets {string.Join(", ", missing)} from {id} through {parentPath}. If the app uses {id} directly, add a package reference to it.",
                    [new Evidence(project, Symbol: id)]
                );
        }
    }

    internal static Task<RestoreResult> RestorePlanned(AppFolder folder, AppPath project, CancellationToken token) =>
        Dotnet.Restore(folder, project, ["-p:RestoreLockedMode=false"], token);

    private static async Task<V9Packages?> Read(ToolRun run, AppFolder folder)
    {
        var path = AppPath.Parse(AppPaths.Project);
        var sources = new PackageSources(await Dotnet.PackageSources(folder, path, run.Token));
        var document =
            folder.Read(path) is { } bytes && ProjectFileDocument.TryParse(bytes, out var project, out _)
                ? project
                : null;
        var original = document is null ? null : ProjectFile.Read(document);
        var otherGroups = original is null
            ? []
            : PackageVersions
                .GroupOtherPackages(original.References.Packages)
                .Where(entry =>
                    !Removals.Any(removal => removal.PackageId.Equals(entry.Id, StringComparison.OrdinalIgnoreCase))
                )
                .ToList();

        var queries = new List<(string Id, Task<(PublishedPackage? Package, ValueList<string> Unread)> Task)>(
            AppLibrary.Count + otherGroups.Count
        );
        foreach (var id in AppLibrary)
            queries.Add((id, sources.ReadFromVersion(id, First, run.Token)));
        foreach (var (id, items) in otherGroups)
        {
            NuGetVersion? currentVersion =
                items is [var single] && PackageVersions.TryReadEditable(single, out var parsed, out _) ? parsed : null;
            queries.Add(
                (id, sources.ReadForChoice(id, currentVersion, PackageChoice.IsBuiltForOlderAppLibrary, run.Token))
            );
        }

        await Task.WhenAll(queries.Select(q => q.Task));

        var packages = new List<PublishedPackage>(queries.Count);
        foreach (var (id, task) in queries)
        {
            var (package, unread) = await task;
            if (package is not null)
                packages.Add(package);
            else if (unread.Count > 0)
                run.Report(
                    Finding.Warning(
                        "project.packageNotRead",
                        $"Could not read {id} from the app's package sources ({string.Join("; ", unread)}). The upgrade does not know which versions of it there are."
                    )
                );
        }

        var plan = Plan(folder.AppFile(folder.File(path)) ?? path, original, new PublishedPackages(packages));
        if (document is null || plan.LibraryVersion is null)
            return plan;

        var proposedContent = plan.ForRestore(document);
        folder.Replace(path, proposedContent);
        var restore = await RestorePlanned(folder, path, run.Token);
        // A restore that stops before NuGet writes the graph still leaves what the app library itself asks for.
        var minimums = new Dictionary<string, NuGetVersion>(plan.Minimums, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, min) in restore.Minimums)
        {
            if (!minimums.TryGetValue(id, out var known) || min > known)
                minimums[id] = min;
        }

        RestoredPlan? restored = null;
        if (restore.Error is null && ProjectFileDocument.TryParse(proposedContent.Encode(), out var restoredDoc, out _))
        {
            restored = new RestoredPlan(
                folder.Snapshot,
                ProjectFile.Read(restoredDoc),
                restore,
                [.. Dotnet.UpdatedLockFiles(folder, folder.Snapshot)]
            );
        }

        return plan with
        {
            Minimums = minimums,
            Restored = restored,
        };
    }

    internal bool MatchesRestored(AppSnapshot after, AppPath projectPath)
    {
        if (Restored is not { Result.Error: null } cached)
            return false;

        if (after.Find(projectPath)?.Content.Open(FormsAppFiles.Project) is not ProjectFileDocument afterDoc)
            return false;

        var afterProject = ProjectFile.Read(afterDoc);
        if (
            cached.Project.ImportsFiles != afterProject.ImportsFiles
            || cached.Project.Sdk != afterProject.Sdk
            || !cached.Project.References.Packages.SequenceEqual(afterProject.References.Packages)
            || !cached.Project.References.Projects.SequenceEqual(afterProject.References.Projects)
            || !cached.Project.PackageVersions.SequenceEqual(afterProject.PackageVersions)
            || !cached
                .Project.Properties.Where(p => !IsNonRestoreProperty(p.Name))
                .SequenceEqual(afterProject.Properties.Where(p => !IsNonRestoreProperty(p.Name)))
        )
            return false;

        var includeSiblingProjects = afterProject.References.Projects.Count > 0;
        var beforeInputs = cached
            .Source.Paths.Where(p => p != projectPath && AffectsProjectRestore(p, includeSiblingProjects))
            .ToList();
        var afterInputs = after
            .Paths.Where(p => p != projectPath && AffectsProjectRestore(p, includeSiblingProjects))
            .ToList();
        if (beforeInputs.Count != afterInputs.Count)
            return false;
        for (var i = 0; i < beforeInputs.Count; i++)
        {
            if (beforeInputs[i] != afterInputs[i])
                return false;
            if (!ReferenceEquals(cached.Source.Find(beforeInputs[i])?.Content, after.Find(afterInputs[i])?.Content))
                return false;
        }
        return true;
    }

    private static bool AffectsProjectRestore(AppPath path, bool includeSiblingProjects)
    {
        var name = path.FileName;
        if (
            name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase)
        )
            return includeSiblingProjects;
        return name.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)
            || name.Equals("nuget.config", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".rsp", StringComparison.OrdinalIgnoreCase)
            || name.Equals("global.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNonRestoreProperty(string name) =>
        name.Equals("AssemblyName", StringComparison.OrdinalIgnoreCase)
        || name.Equals("ImplicitUsings", StringComparison.OrdinalIgnoreCase)
        || name.Equals("NoWarn", StringComparison.OrdinalIgnoreCase);

    internal static V9Packages Plan(AppPath path, ProjectFile? project, PublishedPackages published)
    {
        var target = Target(published);
        var references = project?.References.Packages ?? [];
        var library = new List<PackageMove>();
        foreach (var item in references.Where(item => IsAppLibrary(item.Name)))
        {
            if (
                target is not null
                && item.Version is { } from
                && PackageVersions.TryReadEditable(item, out var version, out _)
                && version < target
            )
                library.Add(new PackageMove(item.Name, from, target.ToString()));
        }

        var others = new List<PackageChoice>();
        foreach (var (id, items) in PackageVersions.GroupOtherPackages(references))
        {
            if (Removals.Any(removal => removal.PackageId.Equals(id, StringComparison.OrdinalIgnoreCase)))
                continue;

            if (PackageChoice.For(path, id, items, published.Find(id), target) is { } choice)
                others.Add(choice);
        }

        return new V9Packages(
            V9Framework.For(project),
            target,
            [.. AppLibrary.Where(id => published.Find(id) is null)],
            [.. library],
            [.. others],
            target is not null && project is not null
                ? LibraryMinimums(published, target, project)
                : new Dictionary<string, NuGetVersion>()
        );
    }

    public void WriteLibrary(ProjectFileWriter write)
    {
        foreach (var move in LibraryMoves)
            move.Write(write);
        // Upgraded async methods may have nothing to await (CS1998), and templates suppress XML doc warnings (CS1591).
        write.IgnoreWarnings("1591", "1998");
    }

    internal TextContent ForRestore(ProjectFileDocument document)
    {
        var edit = document.Edit();
        var write = new ProjectFileWriter(edit);
        WriteLibrary(write);
        Framework?.Write(write);
        foreach (var removal in Removals)
            removal.Write(write);
        foreach (var choice in OtherPackages)
            choice.Move?.Write(write);
        var proposed = edit.ToContent();
        if (!ProjectFileDocument.TryParse(proposed.Encode(), out var updated, out _))
            throw new InvalidOperationException("The proposed project could not be read.");

        var pins = updated.Edit();
        PackageMinimums.Raise(
            AppPath.Parse(AppPaths.Project),
            ProjectFile.Read(updated),
            new ProjectFileWriter(pins),
            Minimums,
            First.Major
        );
        return pins.ToContent();
    }

    // A direct pin wins over a transitive dependency. Unless we first raise it to the library's minimum,
    // NuGet shows the dependencies of the old version and can miss a second downgrade.
    private static Dictionary<string, NuGetVersion> LibraryMinimums(
        PublishedPackages published,
        NuGetVersion target,
        ProjectFile project
    )
    {
        var floors = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var libraryId in AppLibrary)
        {
            var reference = project.References.Packages.FirstOrDefault(item =>
                string.Equals(item.Name, libraryId, StringComparison.OrdinalIgnoreCase)
            );
            var version =
                PackageVersions.TryParseExact(reference?.Version, out var current, out _) && current > target
                    ? current
                    : target;
            if (
                published.Find(libraryId)?.Find(version) is not { } libraryVersion
                || PackageVersions.SelectNeeds(libraryVersion, V9Framework.Base) is not { } needs
            )
                continue;

            foreach (var needed in needs.Packages)
            {
                if (
                    IsAppLibrary(needed.Id)
                    || !needed.Versions.HasLowerBound
                    || !needed.Versions.IsMinInclusive
                    || needed.Versions.MinVersion is not { } min
                )
                    continue;

                if (!floors.TryGetValue(needed.Id, out var existing) || min > existing)
                    floors[needed.Id] = min;
            }
        }

        return floors;
    }
}
