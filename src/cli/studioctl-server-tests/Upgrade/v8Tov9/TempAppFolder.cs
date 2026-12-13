using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using LibGit2Sharp;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// A disposable app folder (repo-root layout with an <c>App/</c> subfolder) in the system temp
/// directory, for running the v8-to-v9 migrators against synthetic fixtures.
/// </summary>
internal sealed class TempAppFolder : IDisposable
{
    public string Root { get; }
    internal UpgradeApp App { get; }
    public AppFiles Files => App.Files;

    // Only SDK operations install intermediate revisions while they run.
    internal static CandidateWriter DirectEdits { get; } = new(FileInstallation.ApplyAll);

    internal MigrationContext Context => new(App, TestContext.Current.CancellationToken);

    internal static async Task<MigrationResult> ApplyAsync(Task<MigrationResult> proposal) => Apply(await proposal);

    internal static MigrationResult Apply(MigrationResult proposal)
    {
        FileInstallation.ApplyAll(proposal.Edits);
        foreach (var folder in proposal.Retirements)
            FileInstallation.Retire(folder);
        return proposal;
    }

    internal LayoutSetPlan MoveLayouts()
    {
        var migrator = new LayoutSetsToTaskUiMigrator(Files);
        var plan = migrator.ReadLayoutPlan();
        Apply(migrator.ToResult(plan));
        return plan;
    }

    internal CSharpSourceScanner Scan() => new(Path.Combine(Root, AppPaths.App));

    internal MigrationPipeline Pipeline(UpgradeReport report, CancellationToken token) =>
        new(new ChangeJournal(Root, UpgradeWorkspace.HashFiles(Root, token)), report, token);

    public TempAppFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), "studioctl-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        Root = ResolvePhysicalPath(path);
        App = UpgradeApp.Open(Root);
    }

    /// <summary>
    /// The path with every symlinked segment resolved. On macOS the temp folder sits behind "/var",
    /// which links to "/private/var". Git resolves that, so a fixture holding the unresolved path makes
    /// repository-relative lookups miss every file - and any test of behaviour that runs against
    /// <c>HEAD</c> would quietly pass without exercising anything.
    /// </summary>
    private static string ResolvePhysicalPath(string path)
    {
        var resolved = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(resolved))
            return path;

        foreach (var segment in Path.GetRelativePath(resolved, path).Split(Path.DirectorySeparatorChar))
        {
            resolved = Path.Combine(resolved, segment);
            if (Directory.ResolveLinkTarget(resolved, returnFinalTarget: true) is { } target)
                resolved = target.FullName;
        }

        return resolved;
    }

    /// <summary>Records the current fixture as the Git baseline for worktree tests.</summary>
    public void CommitEverything()
    {
        Repository.Init(Root);
        using var repository = new Repository(Root);
        Commands.Stage(repository, "*");
        var author = new Signature("studioctl tests", "tests@example.com", DateTimeOffset.UnixEpoch);
        repository.Commit("fixture", author, author);
    }

    /// <summary>Copies a complete fixture using paths relative to the repository root.</summary>
    public void WriteRepository(TestApp app)
    {
        foreach (var file in app.Paths)
        {
            File.WriteAllBytes(PreparePath(Root, file), app.ReadBytes(file));
        }
    }

    public string Write(string relativePath, string content)
    {
        var path = PreparePath(Root, "App", relativePath);
        File.WriteAllText(path, content);
        return path;
    }

    public string WriteBytes(string relativePath, byte[] content)
    {
        var path = PreparePath(Root, "App", relativePath);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static string PreparePath(params ReadOnlySpan<string> segments)
    {
        var path = Path.Combine(segments);
        if (Path.GetDirectoryName(path) is { } directory)
            Directory.CreateDirectory(directory);
        return path;
    }

    public string Read(string relativePath) => File.ReadAllText(Path.Combine(Root, "App", relativePath));

    public byte[] ReadBytes(string relativePath) => File.ReadAllBytes(Path.Combine(Root, "App", relativePath));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp state; leftovers are harmless. A recursive delete can also
            // hit UnauthorizedAccessException (e.g. a read-only file), which must not fail the run.
        }
    }
}
