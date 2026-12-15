using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// Set STUDIOCTL_UPGRADE_CORPUS to a UTF-8 text file with one absolute app repository root per line.
/// Select snapshots outside this test. The runner never builds, restores or publishes an app.
/// Use the detailed console logger for totals. Only aggregate JSON is attached to the test result.
/// </summary>
public sealed partial class OfflineUpgradeCorpusTests(ITestOutputHelper output)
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
        Assert.Equal(0, totals.UnexplainedCompletions);
        Assert.Equal(0, totals.ChangedManualActions);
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

    [Theory]
    [InlineData("<altinn:signeeProviderId>founders</altinn:signeeProviderId>", "", "signing.checkValidator")]
    [InlineData("", "\"maxCount\": 2, ", "signing.checkRequiredSignature")]
    public async Task ASigningToDoThatReviewsTheStepsOwnChangeIsNotALostAction(
        string signatureConfig,
        string maxCount,
        string code
    )
    {
        using var app = new TempAppFolder();
        app.WriteSourceApp();
        app.Write(
            "config/process/process.bpmn",
            BpmnBuilder.Process(SigningSetupMigrationTests.SigningTask("Task_2", signatureConfig))
        );
        app.Write(
            "config/authorization/policy.xml",
            PolicyXmlBuilder.Policy(
                PolicyXmlBuilder.Rule(
                    "1",
                    PolicyXmlBuilder.AnyOf(PolicyXmlBuilder.AllOf(PolicyXmlBuilder.SubjectOrg("ttd"))),
                    PolicyXmlBuilder.AnyOf(
                        PolicyXmlBuilder.AllOf(
                            PolicyXmlBuilder.ResourceOrg("ttd"),
                            PolicyXmlBuilder.ResourceApp("myapp")
                        )
                    ),
                    PolicyXmlBuilder.AnyOf(
                        PolicyXmlBuilder.AllOf(PolicyXmlBuilder.Action("read")),
                        PolicyXmlBuilder.AllOf(PolicyXmlBuilder.Action("write")),
                        PolicyXmlBuilder.AllOf(PolicyXmlBuilder.Action("complete")),
                        PolicyXmlBuilder.AllOf(PolicyXmlBuilder.Action("signature-access"))
                    )
                )
            )
        );
        const string settings =
            "\"allowedContributors\": [\"app:owned\"], \"actionRequiredToRead\": \"signature-access\", "
            + "\"actionRequiredToWrite\": \"signature-access\" ";
        app.Write(
            "config/applicationmetadata.json",
            BpmnBuilder.Metadata(
                $$"""{ "id": "signatures", {{maxCount}}{{settings}}}""",
                $$"""{ "id": "signeeStates", {{settings}}}"""
            )
        );
        var planned = await SigningSetupMigration.Plan(app.Root);
        Assert.Equal(code, Assert.Single(planned.Findings, finding => finding.RequiresManualWork).Code);
        using var list = new TempAppFolder();
        var manifest = list.Write("roots.txt", app.Root);

        var totals = await Measure(manifest, TestContext.Current.CancellationToken);

        Assert.Equal(1, totals.Manual);
        Assert.Equal(1, totals.ReviewsOfChanges);
        Assert.Equal(0, totals.Errors + totals.RepeatedEdits + totals.Regressions + totals.ChangedManualActions);
    }

    [Fact]
    public void DetectsLostAndChangedManualActions()
    {
        var first = UpgradeFinding.Manual(
            "metadata.conflictingBinding",
            "Check binding on 'form' (taskId 'Task_1').",
            [new UpgradeEvidence("App/config/applicationmetadata.json", 2, "form")]
        );
        var second = UpgradeFinding.Manual(
            "metadata.conflictingBinding",
            "Check binding on 'form' (taskId 'Task_2').",
            [new UpgradeEvidence("App/config/applicationmetadata.json", 5, "form")]
        );
        var moved = first with { Evidence = [new UpgradeEvidence("App/config/applicationmetadata.json", 9, "form")] };

        Assert.True(SameManualActions([first, second], [], new Dictionary<string, string>(), null, [second, moved]));
        Assert.False(SameManualActions([first, second], [], new Dictionary<string, string>(), null, [moved]));
        Assert.False(SameManualActions([first, second], [], new Dictionary<string, string>(), null, [first, moved]));
    }

    private static bool ReviewsOwnChange(UpgradeFinding finding, IReadOnlyList<UpgradeChange> changes) =>
        finding.RequiresManualWork
        && (finding.RuleId, finding.Code)
            is
                ("app.pdfServiceTasks", "pdf.reviewCreation")
                or
                (
                    "csharp.notificationClients",
                    "csharp.rewrite.notifications.checkMessage"
                        or "csharp.rewrite.notifications.checkChannels"
                )
                or
                ("app.fiksArkivSettings", "fiksArkiv.reviewSuccessTransition" or "fiksArkiv.reviewErrorTransition")
                or
                ("app.signingSetup", "signing.checkValidator" or "signing.checkRequiredSignature")
        && changes.Any(change => change.Owners.Contains(finding.RuleId, StringComparer.Ordinal));

    private static bool SameManualActions(
        IReadOnlyList<UpgradeFinding> before,
        IReadOnlyList<UpgradeChange> changes,
        IReadOnlyDictionary<string, string> candidateFiles,
        V8LayoutSets? layoutSets,
        IReadOnlyList<UpgradeFinding> after
    )
    {
        var deletedPaths = changes
            .Where(c => c.AfterHash is null)
            .Select(c => c.Path)
            .ToHashSet(StringComparer.Ordinal);
        var createdPages = changes
            .Where(c =>
                c.BeforeHash is null
                && c.AfterHash is not null
                && c.Path.Contains("/layouts/", StringComparison.Ordinal)
                && c.Owners.Any(o => o is "layouts.tasks" or "app.pdfServiceTasks")
            )
            .ToList();
        var markedConfigs = after
            .Where(f => f.Code == "layouts.conditionalPending" && f.Evidence.Count > 0)
            .Select(f => f.Evidence[0].Path)
            .ToHashSet(StringComparer.Ordinal);
        var markedPages = after
            .Where(f => f.Code == "layouts.conditionalPending")
            .SelectMany(f => f.Evidence.Skip(1).Select(e => e.Path))
            .ToHashSet(StringComparer.Ordinal);

        var expected = new List<ActionKey>();
        foreach (var finding in before)
        {
            if (!finding.RequiresManualWork || ReviewsOwnChange(finding, changes))
                continue;

            if (
                finding.Code is "layouts.conditionalTargets" or "layouts.conditionalEmpty"
                && finding.Evidence.Count > 0
                && markedConfigs.Contains(finding.Evidence[0].Path)
            )
                continue;

            if (finding.Code == "layouts.minimum" && finding.Evidence is [{ Path: var sourcePath }, ..])
            {
                var destinations = PageDestinations(sourcePath, createdPages, candidateFiles, layoutSets);
                if (!deletedPaths.Contains(sourcePath))
                    expected.Add(ActionKey.From(finding));
                foreach (var destination in destinations)
                {
                    var movedMessage = finding.Message.Replace(
                        UiRelative(sourcePath),
                        UiRelative(destination),
                        StringComparison.Ordinal
                    );
                    expected.Add(ActionKey.From(finding with { Message = movedMessage }, destination));
                }
                continue;
            }

            expected.Add(ActionKey.From(finding));
        }

        // Every marked conditional set on run 2 must correspond to a failed conditional rule on run 1.
        var expectedMarkedConfigs = before
            .Where(f =>
                f.RequiresManualWork
                && f.Code is "layouts.conditionalTargets" or "layouts.conditionalEmpty"
                && f.Evidence.Count > 0
            )
            .Select(f => f.Evidence[0].Path)
            .ToHashSet(StringComparer.Ordinal);
        if (!markedConfigs.IsSubsetOf(expectedMarkedConfigs))
            return false;

        var actual = after
            .Where(f =>
                f.RequiresManualWork
                && f.Code != "layouts.conditionalPending"
                && !(f.Code == "layouts.pending" && f.Evidence.Count > 0 && markedPages.Contains(f.Evidence[0].Path))
            )
            .Select(f => ActionKey.From(f))
            .ToList();

        var expectedCounts = expected.CountBy(k => k).ToDictionary();
        var actualCounts = actual.CountBy(k => k).ToDictionary();
        return expectedCounts.Count == actualCounts.Count
            && expectedCounts.All(pair => actualCounts.GetValueOrDefault(pair.Key) == pair.Value);
    }

    private static IReadOnlyList<string> PageDestinations(
        string sourcePath,
        IReadOnlyList<UpgradeChange> createdPages,
        IReadOnlyDictionary<string, string> candidateFiles,
        V8LayoutSets? layoutSets
    )
    {
        var fileName = Path.GetFileName(sourcePath);
        var setFolder = LayoutSetFolder(sourcePath);
        var destinations = new List<string>();
        var knownHashes = new HashSet<string>(StringComparer.Ordinal);

        if (candidateFiles.TryGetValue(sourcePath, out var keptHash))
            knownHashes.Add(keptHash);

        // Layout-set moves follow the source layout-sets.json mapping so unrelated sets sharing a page name never collide.
        var taskTargets =
            setFolder is not null && layoutSets is not null
                ? layoutSets
                    .Sets.Where(s => s.Id == setFolder)
                    .SelectMany(s => s.Tasks)
                    .ToHashSet(StringComparer.Ordinal)
                : null;
        foreach (var created in createdPages)
        {
            if (created.Path == sourcePath || Path.GetFileName(created.Path) != fileName)
                continue;
            if (!created.Owners.Contains("layouts.tasks", StringComparer.Ordinal))
                continue;
            if (
                taskTargets is not null
                && (LayoutSetFolder(created.Path) is not { } destFolder || !taskTargets.Contains(destFolder))
            )
                continue;

            destinations.Add(created.Path);
            if (created.AfterHash is { } hash)
                knownHashes.Add(hash);
        }

        // PDF folder copies duplicate page bytes verbatim from the source (or its moved task folder).
        foreach (var created in createdPages)
        {
            if (
                created.Path == sourcePath
                || Path.GetFileName(created.Path) != fileName
                || !created.Owners.Contains("app.pdfServiceTasks", StringComparer.Ordinal)
                || destinations.Contains(created.Path, StringComparer.Ordinal)
            )
                continue;

            if (knownHashes.Count == 0 || (created.AfterHash is { } hash && knownHashes.Contains(hash)))
                destinations.Add(created.Path);
        }

        return destinations;
    }

    private static string? LayoutSetFolder(string path)
    {
        var relative = UiRelative(path);
        var parts = relative.Split('/');
        return parts.Length == 3 && parts[1] == AppPaths.LayoutsFolderName ? parts[0] : null;
    }

    private static V8LayoutSets? ReadLayoutSets(string root)
    {
        var file = Path.Join(root, AppPaths.LayoutSets);
        if (!File.Exists(file))
            return null;
        try
        {
            return V8LayoutSets.Parse(File.ReadAllText(file), out _);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string UiRelative(string path) =>
        path.StartsWith("App/ui/", StringComparison.Ordinal) ? path[7..] : path;

    private static bool SameFiles(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right
    ) =>
        left.Count == right.Count
        && left.All(pair => right.TryGetValue(pair.Key, out var value) && value == pair.Value);

    private sealed record ActionKey(
        string? RuleId,
        string Code,
        UpgradeFindingKind Kind,
        string NormalizedMessage,
        string? EvidencePath
    )
    {
        internal static ActionKey From(UpgradeFinding finding, string? overridePath = null) =>
            new(
                finding.RuleId,
                finding.Code,
                finding.Kind,
                finding.Code is "pdf.reviewCopiedFolder" or "csharp.rewrite.lifecycle.portToStages"
                    ? ""
                    : Normalize(finding.Message),
                overridePath ?? (finding.Evidence.Count > 0 ? finding.Evidence[0].Path : null)
            );

        private static string Normalize(string message) => LineNumberPattern().Replace(message, ":0");
    }

    [GeneratedRegex(@"(?::\d+\b|\bline \d+\b)")]
    private static partial Regex LineNumberPattern();

    private sealed record Totals(
        int Inputs,
        int Completed,
        int Manual,
        int Failed,
        int Unsupported,
        int VerifiedFiles,
        int ReviewsOfChanges,
        int ManualToCompleted,
        int UnexplainedCompletions,
        int ChangedManualActions,
        int RepeatedEdits,
        int Regressions,
        int Errors
    );

    private readonly record struct Observation(
        UpgradeOutcome? First,
        int Files = 0,
        UpgradeOutcome? Second = null,
        bool ChangedAgain = false,
        bool ChangedManualActions = false,
        int Reviews = 0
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
            ReviewsOfChanges: results.Sum(r => r.Reviews),
            UnexplainedCompletions: results.Count(r =>
                r is { First: UpgradeOutcome.Manual, Second: UpgradeOutcome.Completed, Reviews: 0 }
            ),
            ManualToCompleted: results.Count(r =>
                r is { First: UpgradeOutcome.Manual, Second: UpgradeOutcome.Completed }
            ),
            ChangedManualActions: results.Count(r => r.ChangedManualActions),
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
        var (outcome, candidate, originalFindings) = await Run(first, root, token);
        if (outcome is UpgradeOutcome.Failed or UpgradeOutcome.Unsupported)
            return new Observation(outcome);

        var reviews = originalFindings.Count(f => ReviewsOwnChange(f, candidate.Changes));

        // An independent journal must start from exactly the tree that passed verification.
        using var second = UpgradeWorkspace.Create(first.Root, token);
        if (!SameFiles(second.Source.Files, candidate.Files))
            throw new InvalidDataException();
        var layoutSets = ReadLayoutSets(root);
        var (again, repeated, remainingFindings) = await Run(second, first.Root, token);
        return new Observation(
            outcome,
            candidate.Changes.Count,
            again,
            !SameFiles(repeated.Files, candidate.Files),
            !SameManualActions(originalFindings, candidate.Changes, candidate.Files, layoutSets, remainingFindings),
            reviews
        );
    }

    private static async Task<(
        UpgradeOutcome Outcome,
        UpgradeCandidate Candidate,
        IReadOnlyList<UpgradeFinding> Findings
    )> Run(UpgradeWorkspace copy, string sourceRoot, CancellationToken token)
    {
        var report = new UpgradeReport();
        var outcome = await OfflineUpgrade.Run(copy, report, token);
        if (!SameFiles(copy.Source.Files, UpgradeWorkspace.HashFiles(sourceRoot, token)))
            throw new InvalidDataException();
        var candidate = OfflineUpgrade.Migrations.InspectCandidate(copy, token);
        var findings = report.Findings.ToArray();
        var hasTodo = findings.Any(f => f.RequiresManualWork);
        if (
            outcome == UpgradeOutcome.Refused
            || (outcome == UpgradeOutcome.Completed && hasTodo)
            || (outcome == UpgradeOutcome.Unsupported && !SameFiles(candidate.Files, copy.Source.Files))
            || candidate.Changes.Any(c => c.Owners.Count == 0)
        )
            throw new InvalidDataException();
        var normalized = findings
            .Select(f => f with { Message = f.Message.Replace(copy.Root, "<root>", StringComparison.Ordinal) })
            .ToArray();
        return (outcome, candidate, normalized);
    }
}
