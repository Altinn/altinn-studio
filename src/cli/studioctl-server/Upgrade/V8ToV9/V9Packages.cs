using System.Xml;
using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

internal sealed record PackageRemoval(string Id, string Name, string PackageId, string Reason)
{
    public bool Write(ProjectFileWriter writer) => writer.RemovePackageReference(PackageId);
}

/// <param name="Id">The package, as the project names it.</param>
/// <param name="From">The version the project asks for.</param>
/// <param name="To">The version to ask for.</param>
/// <param name="Replacement">The package to reference instead, or <c>null</c> for another version of the same.</param>
internal sealed record PackageMove(string Id, string From, string To, string? Replacement = null)
{
    public void Write(ProjectFileWriter writer)
    {
        if (Replacement is null)
            writer.SetPackageReferenceVersion(Id, To);
        else
            writer.ReplacePackageReference(Id, Replacement, To);
    }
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

    /// <summary>The client for Fiks. It is released with the app library, and works with the same version of it.</summary>
    public const string FiksClient = "Altinn.App.Clients.Fiks";

    /// <summary>The first version of v9 that an app can be moved to.</summary>
    public static readonly NuGetVersion First = NuGetVersion.Parse("9.0.0-preview.18");

    public static readonly Derived<V9Packages> Value = Derived.InIsolatedFolder<V9Packages>(
        Id,
        "Package versions",
        Read
    );

    /// <summary>
    /// The released package a package ID stands for, when it is one of those released together: for its own name, or
    /// the name its pull request builds have, such as <c>Altinn.App.Api.Experimental</c>.
    /// </summary>
    public static string? ReleasedName(string id) =>
        AppLibrary
            .Append(FiksClient)
            .FirstOrDefault(name =>
                string.Equals(name, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name + FormsAppLibrary.ExperimentalSuffix, id, StringComparison.OrdinalIgnoreCase)
            );

    /// <summary>Whether a package ID is a pull request build of one of the packages released together.</summary>
    public static bool IsPullRequestBuild(string id) =>
        ReleasedName(id) is { } released && !string.Equals(released, id, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a package ID is one of the two packages of the app library, or a pull request build of one.</summary>
    public static bool IsAppLibrary(string id) => ReleasedName(id) is { } released && AppLibrary.Contains(released);

    /// <summary>
    /// The version of the app library to move to: the newest listed for both packages in v9, a release before a
    /// prerelease. <c>null</c> when the sources have none, or one of the packages is not known.
    /// </summary>
    /// <param name="packages">What the sources publish.</param>
    /// <param name="withFiksClient">
    /// Whether the app references the Fiks client. The version is then one that it has too, when there is any.
    /// </param>
    public static NuGetVersion? Target(PublishedPackages packages, bool withFiksClient = false)
    {
        if (
            withFiksClient
            && packages.Find(FiksClient) is { } fiks
            && Newest(packages, fiks.Versions.Where(version => version.Listed).Select(version => version.Version))
                is { } shared
        )
            return shared;
        return Newest(packages, null);
    }

    private static NuGetVersion? Newest(PublishedPackages packages, IEnumerable<NuGetVersion>? shared)
    {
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
            .Concat(AppLibrary.SelectMany(id => new[] { id, id + FormsAppLibrary.ExperimentalSuffix }))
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

    internal static async Task<(RestoreResult Result, ValueList<FileWrite> LockFiles)> RestorePlanned(
        AppFolder folder,
        AppPath project,
        CancellationToken token
    )
    {
        var result = await Dotnet.Restore(folder, project, ["-p:RestoreLockedMode=false"], token);
        return (result, result.Error is null ? [.. Dotnet.UpdatedLockFiles(folder, folder.Snapshot)] : []);
    }

    private static async Task<V9Packages?> Read(ToolRun run, AppFolder folder)
    {
        var path = AppPath.Parse(AppPaths.Project);
        var sources = new PackageSources(await Dotnet.PackageSources(folder, path, run.Token));
        var document =
            folder.Read(path) is { } bytes && ProjectFileDocument.TryParse(bytes, out var project, out _)
                ? project
                : null;
        var original = document is null ? null : ProjectFile.Read(document);
        var referenced = (original?.References.Packages ?? [])
            .Where(item => item.Operation == ProjectReferenceItems.Operation.Include)
            .Select(item => item.Name)
            .Where(name => !name.Contains('$', StringComparison.Ordinal))
            .Select(name => ReleasedName(name) ?? name);
        var ids = AppLibrary.Concat(referenced).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var results = await Task.WhenAll(ids.Select(id => sources.Read(id, run.Token)));
        var packages = new List<PublishedPackage>(ids.Count);
        foreach (var (id, (package, unread)) in ids.Zip(results))
        {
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
        var (restore, lockFiles) = await RestorePlanned(folder, path, run.Token);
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
            restored = new RestoredPlan(folder.Snapshot, ProjectFile.Read(restoredDoc), restore, lockFiles);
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

        // Only ignore the migration's assembly, using and warning settings for simple projects.
        // Conditional references or imports can turn any one of them into a restore input.
        var afterProject = ProjectFile.Read(afterDoc);
        if (
            cached.Project.ImportsFiles
            || afterProject.ImportsFiles
            || HasCustomBuildLogic(afterDoc)
            || afterDoc.Content.Value.Contains("$(AssemblyName)", StringComparison.OrdinalIgnoreCase)
            || afterDoc.Content.Value.Contains("$(ImplicitUsings)", StringComparison.OrdinalIgnoreCase)
            || afterProject.References.Projects.Count != 0
            || cached.Project.References.Projects.Count != 0
            || afterProject.References.Packages.Any(RequiresEvaluation)
            || afterProject.PackageVersions.Any(RequiresEvaluation)
            || afterProject.Properties.Any(property => property.Conditional)
            || cached.Project.Sdk != afterProject.Sdk
            || !cached.Project.References.Packages.SequenceEqual(afterProject.References.Packages)
            || !cached.Project.PackageVersions.SequenceEqual(afterProject.PackageVersions)
            || !cached
                .Project.Properties.Where(p => !IsNonRestoreProperty(p.Name))
                .SequenceEqual(afterProject.Properties.Where(p => !IsNonRestoreProperty(p.Name)))
        )
            return false;

        if (after.Paths.Any(IsBuildImport) || cached.Source.Paths.Any(IsBuildImport))
            return false;
        return Inputs(cached.Source).SequenceEqual(Inputs(after));

        static IEnumerable<SnapshotFile?> Inputs(AppSnapshot app) =>
            app.Paths.Where(AffectsProjectRestore).Select(app.Find);
    }

    // Read decoded values: MSBuild expands an expression even if its characters were XML-escaped.
    private static bool RequiresEvaluation(ProjectReferenceItems.Item item) =>
        item.Conditional || Dynamic(item.Name) || Dynamic(item.Version) || Dynamic(item.VersionOverride);

    private static bool Dynamic(string? value) =>
        value is not null
        && (
            value.Contains("$(", StringComparison.Ordinal)
            || value.Contains("@(", StringComparison.Ordinal)
            || value.Contains("%(", StringComparison.Ordinal)
        );

    // ProjectFile omits targets and branches. A restore hook can read files changed by the upgrade.
    // The template's documentation copy runs only after Build.
    private static bool HasCustomBuildLogic(ProjectFileDocument document)
    {
        using var input = new StringReader(document.Content.Value);
        using var reader = XmlReader.Create(
            input,
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null }
        );
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1)
                continue;
            if (reader.LocalName.Equals("Choose", StringComparison.OrdinalIgnoreCase))
                return true;
            if (
                reader.LocalName.Equals("Target", StringComparison.OrdinalIgnoreCase)
                && (
                    reader.GetAttribute("Name") != "CopyXMLFromPackagesForBuild"
                    || reader.GetAttribute("AfterTargets") != "Build"
                    || reader.AttributeCount != 2
                )
            )
                return true;
        }
        return false;
    }

    private static bool IsBuildImport(AppPath path) =>
        path.FileName.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
        || path.FileName.EndsWith(".targets", StringComparison.OrdinalIgnoreCase);

    private static bool AffectsProjectRestore(AppPath path)
    {
        var name = path.FileName;
        return name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase)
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
        var references = project?.References.Packages ?? [];
        var target = Target(published, references.Any(item => ReleasedName(item.Name) == FiksClient));
        var library = new List<PackageMove>();
        foreach (var item in references.Where(item => IsAppLibrary(item.Name)))
        {
            if (
                target is not null
                && item.Version is { } from
                && PackageVersions.TryReadEditable(item, out var version, out _)
                && (version < target || IsPullRequestBuild(item.Name))
            )
                library.Add(MoveTo(item.Name, from, target));
        }

        var others = new List<PackageChoice>();
        var fiks = references.Where(item => ReleasedName(item.Name) == FiksClient).ToList();
        if (
            fiks.Count > 0
            && PackageChoice.ForFiksClient(
                path,
                fiks,
                published.Find(FiksClient),
                FiksTarget(references, published, target)
            )
                is { } client
        )
            others.Add(client);

        foreach (var (id, items) in PackageVersions.GroupOtherPackages(references))
        {
            if (
                ReleasedName(id) == FiksClient
                || Removals.Any(removal => removal.PackageId.Equals(id, StringComparison.OrdinalIgnoreCase))
            )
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

    // The version the app library ends up at, which can be a newer one that the app has chosen.
    private static NuGetVersion? FiksTarget(
        IEnumerable<ProjectReferenceItems.Item> references,
        PublishedPackages published,
        NuGetVersion? target
    ) =>
        references
            .Where(item => IsAppLibrary(item.Name) && !IsPullRequestBuild(item.Name))
            .Select(item => PackageVersions.TryReadEditable(item, out var version, out _) ? version : null)
            .OfType<NuGetVersion>()
            .Where(version => published.Find(FiksClient)?.Find(version) is not null)
            .Append(target)
            .Max();

    /// <summary>The move of one of the packages released together, from a pull request build to the released one.</summary>
    public static PackageMove MoveTo(string id, string from, NuGetVersion target) =>
        new(id, from, target.ToString(), IsPullRequestBuild(id) ? ReleasedName(id) : null);

    /// <summary>What a person is told about the move of one of the packages released together.</summary>
    public static Finding Moved(AppPath path, PackageMove move, string code)
    {
        if (move.Replacement is not { } released)
            return Finding.Changed(
                code,
                $"Moved {move.Id} from {move.From} to {move.To} in {path}.",
                [new Evidence(path, Symbol: move.Id)]
            );

        var isLater =
            PackageVersions.TryParseExact(move.From, out var from, out _)
            && PackageVersions.TryParseExact(move.To, out var to, out _)
            && from > to;
        return Finding.Warning(
            "project.pullRequestBuildReplaced",
            isLater
                ? $"{move.Id} {move.From} is a pull request build of a version after {move.To}. Replaced it with the "
                    + $"released {released} {move.To}, which does not have that pull request's changes. Set a release "
                    + "that has them, if the app needs them."
                : $"{move.Id} {move.From} is a pull request build. Replaced it with the released {released} {move.To}, "
                    + "which has that pull request's changes only if it was merged before that release.",
            [new Evidence(path, Symbol: move.Id)]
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
