using System.Collections.Concurrent;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// Set STUDIOCTL_UPGRADE_CORPUS to a UTF-8 text file with one absolute app repository root per line.
/// Select snapshots outside this test. The runner never builds, restores or publishes an app.
/// Use the detailed console logger for totals. Only aggregate JSON is attached to the test result.
/// </summary>
public sealed class OfflineUpgradeCorpusTests(ITestOutputHelper output)
{
    [Fact]
    public async Task LocalSnapshots()
    {
        var manifest = Environment.GetEnvironmentVariable("STUDIOCTL_UPGRADE_CORPUS");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(manifest), "Set STUDIOCTL_UPGRADE_CORPUS to run local snapshots.");

        var totals = await Measure(manifest, TestContext.Current.CancellationToken);
        var json = JsonSerializer.Serialize(totals);
        TestContext.Current.AddAttachment("upgrade-corpus.json", json);
        output.WriteLine(json);
        Assert.True(totals.Inputs > 0, "The manifest contains no snapshots.");
        Assert.Equal(0, totals.Errors);
        Assert.Equal(0, totals.RepeatedEdits);
        Assert.Equal(0, totals.Regressions);
        Assert.Equal(0, totals.ManualToCompleted);
    }

    [Fact]
    public async Task OnlyPrivateCopiesChangeAndOnlyTotalsLeaveTheRunner()
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.Write("ui/layout-sets.json", """{"sets":[{"id":"form","tasks":["Task_1"]}]}""");
        app.Write("ui/form/layouts/Page.json", """{"data":{"layout":[]}}""");
        var project = app.ReadBytes("App.csproj");
        using var unsupported = new TempAppFolder();
        unsupported.Write("App.csproj", "<Project/>");
        using var list = new TempAppFolder();
        var manifest = list.Write("roots.txt", $"{app.Root}\n\n{unsupported.Root}\n");

        var totals = await Measure(manifest, TestContext.Current.CancellationToken);

        Assert.Equal(2, totals.Inputs);
        Assert.Equal(1, totals.Manual);
        Assert.Equal(1, totals.Unsupported);
        Assert.True(totals.VerifiedFiles > 0);
        Assert.Equal(0, totals.Errors + totals.RepeatedEdits + totals.Regressions);
        Assert.Equal(project, app.ReadBytes("App.csproj"));
        Assert.True(File.Exists(Path.Join(app.Root, "App/ui/layout-sets.json")));
        Assert.False(Directory.Exists(Path.Join(app.Root, "App/obj")));

        list.Write("roots.txt", Path.Join(list.Root, "private-missing-folder"));
        var failed = await Measure(manifest, TestContext.Current.CancellationToken);
        Assert.Equal(1, failed.Errors);
        Assert.DoesNotContain("private-missing-folder", JsonSerializer.Serialize(failed), StringComparison.Ordinal);
    }

    private sealed record Totals(
        int Inputs,
        int Completed,
        int Manual,
        int Failed,
        int Unsupported,
        int VerifiedFiles,
        int ManualToCompleted,
        int RepeatedEdits,
        int Regressions,
        int Errors
    );

    private readonly record struct Observation(
        UpgradeOutcome? First,
        int Files = 0,
        UpgradeOutcome? Second = null,
        bool ChangedAgain = false
    );

    private static async Task<Totals> Measure(string manifest, CancellationToken token)
    {
        string[] roots;
        try
        {
            roots = await File.ReadAllLinesAsync(manifest, token);
        }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException("Unable to read the local snapshot manifest.");
        }

        var results = new ConcurrentBag<Observation>();
        await Parallel.ForEachAsync(
            roots.Where(root => !string.IsNullOrWhiteSpace(root)),
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token },
            async (root, cancellation) =>
            {
                try
                {
                    results.Add(await CheckSnapshot(root, cancellation));
                }
                catch (Exception)
                {
                    cancellation.ThrowIfCancellationRequested();
                    // Paths, exceptions and report messages may identify an app. Never forward them to xUnit.
                    results.Add(new Observation(null));
                }
            }
        );

        return new Totals(
            Inputs: results.Count,
            Completed: results.Count(r => r.First == UpgradeOutcome.Completed),
            Manual: results.Count(r => r.First == UpgradeOutcome.Manual),
            Failed: results.Count(r => r.First == UpgradeOutcome.Failed),
            Unsupported: results.Count(r => r.First == UpgradeOutcome.Unsupported),
            VerifiedFiles: results.Sum(r => r.Files),
            ManualToCompleted: results.Count(r =>
                r is { First: UpgradeOutcome.Manual, Second: UpgradeOutcome.Completed }
            ),
            RepeatedEdits: results.Count(r => r.ChangedAgain),
            Regressions: results.Count(r =>
                r.Second is UpgradeOutcome.Failed or UpgradeOutcome.Unsupported
                || r is { First: UpgradeOutcome.Completed, Second: UpgradeOutcome.Manual }
            ),
            Errors: results.Count(r => r.First is null)
        );
    }

    private static async Task<Observation> CheckSnapshot(string root, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(root))
            throw new InvalidDataException();

        using var first = UpgradeWorkspace.Create(root, token);
        var (outcome, candidate) = await Run(first, token);
        if (outcome is UpgradeOutcome.Failed or UpgradeOutcome.Unsupported)
            return new Observation(outcome);

        // An independent journal must start from exactly the tree that passed verification.
        using var second = UpgradeWorkspace.Create(first.Root, token);
        if (second.SourceDigest != candidate.Digest)
            throw new InvalidDataException();
        var (again, repeated) = await Run(second, token);
        return new Observation(outcome, candidate.Changes.Count, again, repeated.Digest != candidate.Digest);
    }

    private static async Task<(UpgradeOutcome Outcome, UpgradeCandidate Candidate)> Run(
        UpgradeWorkspace copy,
        CancellationToken token
    )
    {
        var report = new UpgradeReport();
        var outcome = await OfflineUpgrade.Run(copy.Root, report, TextWriter.Null, copy.Journal, token);
        copy.EnsureSourceUnchanged(token);
        var candidate = copy.InspectCandidate(token, requireOwnership: true);
        var hasTodo =
            report.Steps.SelectMany(s => s.Messages).Any(m => m.Status == UpgradeMessageStatus.Todo)
            || report.Findings.Any(f => f.Severity == UpgradeSeverity.Manual);
        if (
            outcome == UpgradeOutcome.Refused
            || (outcome == UpgradeOutcome.Completed && hasTodo)
            || (outcome == UpgradeOutcome.Unsupported && candidate.Digest != copy.SourceDigest)
            || candidate.Changes.Any(c => c.Owners.Count == 0)
        )
            throw new InvalidDataException();
        return (outcome, candidate);
    }
}
