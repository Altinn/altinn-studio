using System.Collections.Concurrent;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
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

    [Fact]
    public void DetectsOneLostActionEvenIfManualWorkRemains()
    {
        var location = new UpgradeEvidence("App/config/applicationmetadata.json", 2, "")
        {
            Binding = new TaskBindingLocation(0, "form", "Task_1", "ALTINNAPP0603", 12, 20),
        };
        var first = UpgradeFinding.Decision(
            "metadata.conflictingBinding",
            "metadata",
            "resolveBinding",
            UpgradeSeverity.Manual,
            UpgradeDisposition.Manual,
            [location]
        );
        var second = first with
        {
            Evidence = [location with { Binding = location.Binding with { TaskId = "Task_2" } }],
        };
        var moved = first with
        {
            Evidence = [location with { Line = 4, Binding = location.Binding with { Start = 24, End = 32 } }],
        };

        Assert.True(SameManualActions([first, second], [second, moved]));
        Assert.False(SameManualActions([first, second], [moved]));
        Assert.False(SameManualActions([first, second], [first, moved]));
    }

    [Fact]
    public void ComparesActionsAndTheirGroupedSitesEvenWithinOneTopic()
    {
        var one = new CSharpApiMatch("Handler.cs", 10, "UseClient");
        var two = new CSharpApiMatch("Other.cs", 2, "UseClient");
        var first = Assert.Single(WarnOnlyDetector.Report(ApiAction.RemoveClientOverride, [one, two]).Findings);
        var second = Assert.Single(WarnOnlyDetector.Report(ApiAction.ReplaceTokenProvider, [one]).Findings);
        var moved = Assert.Single(
            WarnOnlyDetector.Report(ApiAction.RemoveClientOverride, [new("Handler.cs", 20, "UseClient"), two]).Findings
        );

        Assert.True(SameManualActions([first, second], [second, moved]));
        Assert.False(SameManualActions([first, second], [first]));
        Assert.False(SameManualActions([first, second], [first, second, second]));
        var split = first.Evidence.Select(e => first with { Evidence = [e] }).ToList();
        Assert.False(SameManualActions([first], split));
        Assert.False(SameManualActions([first], [split[0]]));
    }

    [Fact]
    public void SignatureComparisonsIgnoreLineShiftsButKeepTheInterfaceAndDelegateUsages()
    {
        static UpgradeFinding MethodGroup(
            int line,
            string contract = "IOrderDetailsCalculator",
            string caller = "Client.cs"
        )
        {
            var target = new SignatureTarget(
                new CSharpLocation("Calculator.cs", line, line - 2),
                "Calculator.CalculateOrderDetails",
                contract
            );
            return target.Manual(
                "csharp.rewrite.cancellation.methodGroup",
                new SignatureContext.Uses([new CSharpLocation(caller, line + 5, line + 3)])
            );
        }

        var first = MethodGroup(7);
        Assert.True(SameManualActions([first], [MethodGroup(15)]));
        Assert.False(SameManualActions([first], [MethodGroup(15, contract: "IOther")]));
        Assert.False(SameManualActions([first], [MethodGroup(15, caller: "Other.cs")]));
    }

    [Fact]
    public void PipelineComparisonsIgnoreMovedLinesButKeepTheMethodAndEachConstraint()
    {
        static UpgradeFinding Composition(
            int line,
            string member = "SendTask.DefineExecute",
            PipelineConstraint constraint = PipelineConstraint.DifferentOptions
        )
        {
            var method = new CSharpSite(new CSharpLocation("Task.cs", line, line + 3), member);
            var send = new CSharpLocation("Task.cs", line + 1, line + 4);
            var handler = new CSharpLocation("Task.cs", line + 2, line + 5);
            var problem = new PipelineProblem(constraint, send, "Stage", handler);
            return new BlockedPipeline(method, PipelineApi.ServiceTaskVariant, [problem]).Manual();
        }

        var first = Composition(7);
        Assert.True(SameManualActions([first], [Composition(13)]));
        Assert.False(SameManualActions([first], [Composition(13, member: "OtherTask.DefineExecute")]));
        Assert.False(SameManualActions([first], [Composition(13, constraint: PipelineConstraint.MissingArguments)]));
    }

    [Fact]
    public void ComparesCorrectiveDataAndManualWorkBlockedByAPrerequisite()
    {
        var file = new UpgradeEvidence("App/config/Example.json", 0, "")
        {
            FileName = new FileNameCorrection("example.json", false),
        };
        var action = UpgradeFinding.Manual("app.fileNameCase", evidence: [file]);
        var folder = action with { Evidence = [file with { FileName = file.FileName with { IsFolder = true } }] };
        var blocked = action with { Disposition = UpgradeDisposition.Blocked };

        Assert.False(SameManualActions([action], [folder]));
        Assert.False(SameManualActions([blocked], []));
        Assert.False(SameManualActions([action], [blocked]));
    }

    [Fact]
    public void AMarkerKeepsTheRuleAndComponentWhenTheConverterIsNotRunAgain()
    {
        static UpgradeFinding Action(string rule, string component, InjectionStatus status) =>
            UpgradeFinding.Manual(
                "layouts.conditionalTargets",
                new ConditionalTargets(
                    rule,
                    [new InjectionResult(component, status, "page")],
                    status == InjectionStatus.ConversionFailed
                        ? new ConditionalFailure.Syntax(ConditionalSyntaxIssue.Statement)
                        : null
                ),
                "set"
            );

        var original = Action("rule1", "field1", InjectionStatus.ConversionFailed);
        var repeated = Action("rule1", "field1", InjectionStatus.PendingConversion);
        Assert.True(SameManualActions([original], [repeated]));
        Assert.False(SameManualActions([original], []));
        Assert.False(SameManualActions([original], [Action("rule2", "field1", InjectionStatus.PendingConversion)]));
        Assert.False(SameManualActions([original], [Action("rule1", "field2", InjectionStatus.PendingConversion)]));
        Assert.False(SameManualActions([original], [Action("rule1", "field1", InjectionStatus.ComponentNotFound)]));
    }

    [Fact]
    public void APageTransferCarriesEachDecisionToEveryDestinationOnce()
    {
        static UpgradeFinding Minimum(string page, string id = "a") =>
            UpgradeFinding.Manual(
                "layouts.minimum",
                new LayoutRequirement(
                    new LayoutComponent(page, "Input", id),
                    new RequirementConflict.Expression("required")
                ),
                page,
                [UpgradeEvidence.File(page, symbol: "required")]
            );

        static UpgradeFinding Copy(string source, ValueList<string> before, ValueList<string> after) =>
            UpgradeFinding.Changed("layouts.copiedPages", new LayoutFolders([new(source, before, after)], null));

        var original = Minimum("A");
        var copied = Copy("A", ["A"], ["B", "C"]);
        var retained = Copy("B", ["B", "D"], ["B", "D", "E"]);
        Assert.True(SameManualActions([original, copied], [Minimum("C"), Minimum("B")]));
        Assert.False(SameManualActions([original, copied], [Minimum("B")]));
        Assert.False(SameManualActions([original, copied], [Minimum("B"), Minimum("C", "other")]));
        Assert.False(SameManualActions([original, copied], [Minimum("B"), Minimum("D")]));
        Assert.True(
            SameManualActions(
                [original, Minimum("D"), copied, retained],
                [Minimum("B"), Minimum("C"), Minimum("D"), Minimum("E")]
            )
        );
    }

    [Fact]
    public void AReviewIsSpecificToTheRunThatRemovedItsInput()
    {
        var review = UpgradeFinding.ReviewChange("pdf.reviewCreation", subject: "Task_1") with
        {
            RuleId = "app.pdfServiceTasks",
        };
        var edit = new UpgradeChange(AppPaths.Process, "old", "new") { Owners = ["app.pdfServiceTasks"] };
        Assert.True(ReviewsOwnChange(review, [edit]));
        Assert.False(ReviewsOwnChange(review, [edit with { Owners = ["other"] }]));
        Assert.False(ReviewsOwnChange(review, []));
        Assert.False(ReviewsOwnChange(review with { Code = "pdf.reviewLayout" }, [edit]));

        var pending = UpgradeFinding.Manual("pdf.reviewLayout");
        Assert.True(SameManualActions([review, pending], [pending]));
        Assert.False(SameManualActions([review, pending], [review, pending]));
        Assert.False(SameManualActions([review, pending], []));
    }

    // A new exception must identify the input an edit consumes and demonstrate that the review
    // cannot be derived again. The edit must also belong to the rule that raised the decision.
    private static bool ReviewsOwnChange(UpgradeFinding finding, IReadOnlyList<UpgradeChange> changes) =>
        finding is { ReviewsChange: true, RequiresManualWork: true }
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
        && changes.Any(change => change.Owners.Contains(finding.RuleId, StringComparer.Ordinal));

    // A page is checked before layout sets and PDF layouts move it. Follow only recorded successful
    // transfers and keep pre-existing destinations independent. A second copy may follow the first.
    private static IEnumerable<UpgradeFinding> RemainingActions(IReadOnlyList<UpgradeFinding> findings)
    {
        var pending = findings.Where(f => f.RequiresManualWork && !f.ReviewsChange).ToList();
        foreach (var change in findings.Select(f => f.Detail).OfType<LayoutPageChanges>())
        {
            foreach (var transfer in change.Transfers)
            {
                foreach (
                    var action in pending
                        .Where(f => f.Subject == transfer.Source && f.Detail is LayoutRequirement)
                        .ToArray()
                )
                {
                    if (!transfer.After.Contains(transfer.Source, StringComparer.Ordinal))
                        pending.Remove(action);
                    var requirement = action.RequireDetail<LayoutRequirement>();
                    foreach (var path in transfer.After.Except(transfer.Before, StringComparer.Ordinal))
                    {
                        pending.Add(
                            action with
                            {
                                Subject = path,
                                Detail = requirement with { Component = requirement.Component with { Path = path } },
                                Evidence =
                                [
                                    .. action.Evidence.Select(e =>
                                        e.Path == transfer.Source ? e with { Path = path } : e
                                    ),
                                ],
                            }
                        );
                    }
                }
            }
        }
        return pending;
    }

    // A marked set cannot be parsed as ordinary layout JSON on retry. Its retained inputs and
    // markers identify the pending component work even though the converter did not run again.
    private static UpgradeFinding AsPending(UpgradeFinding action, HashSet<string> markedSets)
    {
        if (action.Detail is not ConditionalTargets targets || !markedSets.Contains(action.Subject))
            return action;

        return action with
        {
            Detail = targets with
            {
                Failure = null,
                Targets =
                [
                    .. targets.Targets.Select(target =>
                        target.Status == InjectionStatus.ConversionFailed
                            ? target with
                            {
                                Status = InjectionStatus.PendingConversion,
                            }
                            : target
                    ),
                ],
            },
        };
    }

    // Moving a declaration is harmless. Dropping a site, regrouping two decisions, changing
    // a suggested correction or omitting a blocked manual action is observable to a client.
    private static bool SameManualActions(IReadOnlyList<UpgradeFinding> before, IReadOnlyList<UpgradeFinding> after)
    {
        static Dictionary<ManualAction, int> Actions(IEnumerable<UpgradeFinding> findings) =>
            findings.Where(f => f.RequiresManualWork).CountBy(ManualAction.From).ToDictionary();

        if (after.Any(f => f.ReviewsChange))
            return false;
        var markedSets = after
            .Where(f => f.Detail is ConditionalTargets { FromMarkers: true })
            .Select(f => f.Subject)
            .ToHashSet(StringComparer.Ordinal);
        var expected = Actions(RemainingActions(before).Select(f => AsPending(f, markedSets)));
        var actual = Actions(after);
        return expected.Count == actual.Count && expected.All(pair => actual.GetValueOrDefault(pair.Key) == pair.Value);
    }

    private sealed record ManualAction(
        string? Rule,
        string? Part,
        string Code,
        string Topic,
        string Action,
        string Subject,
        UpgradeSeverity Severity,
        UpgradeDisposition? Disposition,
        ValueList<UpgradeEvidence> Sites,
        UpgradeDetail? Detail
    )
    {
        internal static ManualAction From(UpgradeFinding finding) =>
            new(
                finding.RuleId,
                finding.PartId,
                finding.Code,
                finding.Topic,
                finding.ActionId,
                finding.Subject,
                finding.Severity,
                finding.Disposition,
                [.. finding.Evidence.Select(WithoutOffsets)],
                WithoutLocations(finding.Detail)
            );

        private static UpgradeEvidence WithoutOffsets(UpgradeEvidence site) =>
            site with
            {
                Line = 0,
                Binding = site.Binding is { } binding ? binding with { Start = 0, End = 0 } : null,
            };

        private static UpgradeDetail? WithoutLocations(UpgradeDetail? detail) =>
            detail switch
            {
                // Original describes what happened to the source folder during the copy.
                // The remaining decision concerns the destination folder and its blockers.
                PdfFolderCopy copy => copy with { Original = null, Transfers = default },
                PdfModels models => models with { CreationSites = [.. models.CreationSites.Select(WithoutLines)] },
                CSharpSites changes => changes.MapLocations(WithoutLines),
                RemovedApiSites sites => sites with { Matches = [.. sites.Matches.Select(WithoutLines)] },
                BlockedPipeline blocked => blocked.MapLocations(WithoutLines),
                SignatureDecision change => change with
                {
                    Target = change.Target with
                    {
                        Location = change.Target.Location is { } at ? WithoutLines(at) : null,
                    },
                    Context = change.Context switch
                    {
                        SignatureContext.Uses uses => new SignatureContext.Uses([
                            .. uses.Locations.Select(WithoutLines),
                        ]),
                        SignatureContext.Lifecycle lifecycle => lifecycle with { PendingPort = false },
                        _ => change.Context,
                    },
                },
                _ => detail,
            };

        private static CSharpLocation WithoutLines(CSharpLocation site) => site with { Line = 0, OriginalLine = 0 };

        private static CSharpApiMatch WithoutLines(CSharpApiMatch match) =>
            match with
            {
                Site = WithoutLines(match.Site),
            };
    }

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
        var (outcome, candidate, originalActions) = await Run(first, token);
        if (outcome is UpgradeOutcome.Failed or UpgradeOutcome.Unsupported)
            return new Observation(outcome);

        var reviews = originalActions.Where(f => f.ReviewsChange).ToList();
        if (reviews.Any(f => !ReviewsOwnChange(f, candidate.Changes)))
            throw new InvalidDataException();

        // An independent journal must start from exactly the tree that passed verification.
        using var second = UpgradeWorkspace.Create(first.Root, token);
        if (second.Source.Digest != candidate.Digest)
            throw new InvalidDataException();
        var (again, repeated, remainingActions) = await Run(second, token);
        return new Observation(
            outcome,
            candidate.Changes.Count,
            again,
            repeated.Digest != candidate.Digest,
            !SameManualActions(originalActions, remainingActions),
            reviews.Count
        );
    }

    private static async Task<(
        UpgradeOutcome Outcome,
        UpgradeCandidate Candidate,
        IReadOnlyList<UpgradeFinding> Findings
    )> Run(UpgradeWorkspace copy, CancellationToken token)
    {
        var report = new UpgradeReport();
        var outcome = await OfflineUpgrade.Run(copy, report, token);
        copy.EnsureSourceUnchanged(token);
        var candidate = copy.InspectCandidate(token, OfflineUpgrade.Migrations);
        var assessment = new UpgradeAssessment(outcome, report, copy.Source, candidate);
        var hasTodo = assessment.Findings.Any(f => f.RequiresManualWork);
        if (
            outcome == UpgradeOutcome.Refused
            || (outcome == UpgradeOutcome.Completed && hasTodo)
            || (outcome == UpgradeOutcome.Unsupported && candidate.Digest != copy.Source.Digest)
            || candidate.Changes.Any(c => c.Owners.Count == 0)
        )
            throw new InvalidDataException();
        return (outcome, candidate, assessment.Findings);
    }
}
