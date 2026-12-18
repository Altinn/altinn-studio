using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.PolicyText;

namespace Studioctl.Tests.Upgrade;

public sealed class ServiceOwnerPolicyTests
{
    private const string Id = "app.serviceOwnerPolicy";
    private const string Metadata = """{"id":"ttd/myapp","org":"ttd"}""";

    private static Task<UpgradeRun> Run(string policy, string? metadata = Metadata, string? process = null)
    {
        var app = TestApp.Empty().WithFile(AppPaths.Policy, policy);
        if (metadata is not null)
            app = app.WithFile(AppPaths.Metadata, metadata);
        app = app.WithFile(AppPaths.Process, process ?? Process(Task("Task_1", "data")));
        return UpgradeRun.Of(app, new ServiceOwnerPolicy());
    }

    // The rule the migration adds, as Altinn Studio would write it.
    private static string Added(string id, string org, string app, params string[] actions) =>
        Rule(
            id,
            PolicyEffect.Permit,
            $"Rule added by the v8 to v9 upgrade: gives the app owner {org} the right to {string.Join(", ", actions)} instances of {org}/{app} in any process state. The v9 workflow engine persists process-state transitions to Storage out-of-band as the service owner rather than in-app as the current user.",
            AnyOf(AllOf(SubjectOrg(org))),
            AppResource(org, app),
            Actions(actions)
        );

    private static void AssertUnchanged(UpgradeRun run, string policy)
    {
        Assert.Equal(policy, run.Text(AppPaths.Policy));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task APolicyThatGivesTheServiceOwnerWhatANewAppGivesItIsLeftAsItIs()
    {
        // Complete is given at the end event, which counts because the process has it.
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectRole("dagl")), AllOf(SubjectOrg("ttd"))),
                AppResource(),
                Actions("instantiate", "read")
            ),
            Rule("4", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("write")),
            Rule(
                "5",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceEndEvent("EndEvent_1"))),
                Actions("complete")
            )
        );

        AssertUnchanged(await Run(policy), policy);
    }

    [Fact]
    public async Task ThePolicyOfANewAppIsLeftAsItIs()
    {
        var policy = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Upgrade/TestData/template-policy.xml"),
            TestContext.Current.CancellationToken
        );

        AssertUnchanged(await Run(policy, metadata: null), policy);
    }

    [Fact]
    public async Task ARuleIsAddedForWhatTheServiceOwnerLacksAfterTheRulesThePolicyHas()
    {
        var policy = Policy(Rule("7", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("instantiate", "read")));

        var run = await Run(policy);

        Assert.Equal(
            Policy(
                Rule("7", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("instantiate", "read")),
                Added("8", "ttd", "myapp", "write", "complete")
            ),
            run.Text(AppPaths.Policy)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("policy.addedOwnerGrant", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.True(finding.NeedsReview);
        Assert.Equal(
            [new Evidence(AppPath.Parse(AppPaths.Policy), 0, "urn:altinn:example:ruleid:8")],
            finding.Evidence
        );
        Assert.Contains("ttd the right to write, complete on ttd/myapp", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnAppWhoseNameDesignerWouldNotAcceptStillGetsAutoDeleteAndConfirmation()
    {
        var policy = Policy(
            Rule("1", AnyOf(AllOf(SubjectRole("priv"))), AppResource("ttd", "claims--archive"), Actions("read"))
        );
        var metadata = """
            {
              "id": "ttd/claims--archive",
              "org": "ttd",
              "autoDeleteOnProcessEnd": true,
              "dataTypes": []
            }
            """;
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Policy, policy)
            .WithFile(AppPaths.Metadata, metadata)
            .WithFile(AppPaths.Process, Process(Task("Task_Send", "eFormidling", "serviceTask")));

        var run = await UpgradeRun.Of(app, new Application(), new ServiceOwnerPolicy(), new ConfirmationAtProcessEnd());

        Assert.Empty(run.Step("app.application").Findings);
        Assert.Equal(
            Policy(
                Rule("1", AnyOf(AllOf(SubjectRole("priv"))), AppResource("ttd", "claims--archive"), Actions("read")),
                Added("2", "ttd", "claims--archive", "read", "write", "complete", "delete")
            ),
            run.Text(AppPaths.Policy)
        );
        Assert.Contains("\"confirm\": true", run.Text(AppPaths.Metadata), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRuleGoesBeforeTheObligationsOfThePolicy()
    {
        var obligations =
            "  <xacml:ObligationExpressions>\n"
            + "    <xacml:ObligationExpression FulfillOn=\"Permit\" ObligationId=\"urn:altinn:obligation:1\" />\n"
            + "  </xacml:ObligationExpressions>";
        var policy = Policy(
            Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write")),
            obligations
        );

        var run = await Run(policy);

        Assert.Equal(
            Policy(
                Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write")),
                Added("2", "ttd", "myapp", "complete"),
                obligations
            ),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task SeparateSubjectGroupsMustBothMatchTheServiceOwner()
    {
        var restricted = Rule(
            "1",
            AnyOf(AllOf(SubjectRole("dagl")), AllOf(SubjectOrg("ttd"))),
            AnyOf(
                AllOf(
                    Match(
                        PolicyMatch.StringEqual,
                        "example",
                        "urn:altinn:accesspackage",
                        PolicyAttributes.SubjectCategory
                    )
                )
            ),
            AppResource(),
            Actions("read", "write")
        );
        var complete = Rule("2", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("complete"));

        var run = await Run(Policy(restricted, complete));

        Assert.Equal(
            Policy(restricted, complete, Added("3", "ttd", "myapp", "read", "write")),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task TheSubjectAndActionMustMatchWithinTheSameAlternative()
    {
        var policy = Policy(
            Rule(
                "1",
                AnyOf(
                    AllOf(SubjectOrg("ttd"), Action("instantiate")),
                    AllOf(SubjectRole("dagl"), Action("read")),
                    AllOf(SubjectRole("dagl"), Action("write")),
                    AllOf(SubjectRole("dagl"), Action("complete"))
                ),
                AppResource()
            )
        );

        var run = await Run(policy);

        Assert.EndsWith(
            Added("2", "ttd", "myapp", "read", "write", "complete") + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task TheRuleNamesTheServiceOwnerOfTheAppAndNotTheFirstOneInThePolicy()
    {
        var policy = Policy(
            Rule("1", AnyOf(AllOf(SubjectOrg("brg"))), AppResource("brg", "their-app"), Actions("read")),
            Rule("2", AnyOf(AllOf(SubjectRole("dagl"))), AppResource(), Actions("read", "write"))
        );

        var run = await Run(policy);

        Assert.EndsWith(
            Added("3", "ttd", "myapp", "read", "write", "complete") + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ThePlaceholdersOfAPolicyAreUsedOverWhatTheAppSays()
    {
        var policy = Policy(
            Rule("1", AnyOf(AllOf(SubjectOrg("[ORG]"))), AppResource("[ORG]", "[APP]"), Actions("instantiate", "read"))
        );

        var run = await Run(policy);

        Assert.EndsWith(
            Added("2", "[ORG]", "[APP]", "write", "complete") + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task APlaceholderAndAValueThatStandsForItAreEachReadAsWritten()
    {
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("[ORG]"))),
                AppResource("[ORG]", "myapp"),
                Actions("read", "write", "complete")
            )
        );

        AssertUnchanged(await Run(policy), policy);
    }

    [Fact]
    public async Task WithoutApplicationMetadataTheValuesOfThePolicyAreUsed()
    {
        var policy = Policy(Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("instantiate")));

        var run = await Run(policy, metadata: null);

        Assert.EndsWith(
            Added("2", "ttd", "myapp", "read", "write", "complete") + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ARuleForOneTaskDoesNotGiveWhatTheAppNeedsInEveryTask()
    {
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceTask("Task_1"))),
                Actions("read", "write", "complete")
            )
        );

        var run = await Run(policy);

        Assert.Contains(
            "right to read, write, complete on",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ARuleWithAConditionDoesNotCount()
    {
        var policy = Policy(
            ConditionalRule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write", "complete"))
        );

        var run = await Run(policy);

        Assert.Equal("policy.addedOwnerGrant", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task AValueComparedExactlyMustBeWrittenAsTheAppSaysIt()
    {
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("TTD"))),
                AppResource("TTD", "myapp"),
                Actions("READ", "Write", "complete")
            )
        );

        var run = await Run(policy);

        // The subject and the actions ignore case, and the resource does not.
        Assert.EndsWith(
            Added("2", "ttd", "myapp", "read", "write", "complete") + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AnAppThatDeletesItsInstancesAtProcessEndGivesTheServiceOwnerDelete()
    {
        var policy = Policy(
            Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write", "complete"))
        );

        var run = await Run(policy, """{"id":"ttd/myapp","autoDeleteOnProcessEnd":true}""");

        Assert.EndsWith(
            Added("2", "ttd", "myapp", "delete") + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task TheByteOrderMarkAndLineBreaksOfThePolicyAreKept()
    {
        var policy = Policy(Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("instantiate")))
            .ReplaceLineEndings("\r\n");
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Policy, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(policy)])
            .WithFile(AppPaths.Metadata, Metadata);

        var run = await UpgradeRun.Of(app, new ServiceOwnerPolicy());

        var expected = Policy(
                Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("instantiate")),
                Added("2", "ttd", "myapp", "read", "write", "complete")
            )
            .ReplaceLineEndings("\r\n");
        var written = run.Result.Find(AppPath.Parse(AppPaths.Policy));
        Assert.NotNull(written);
        Assert.Equal(
            [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(expected)],
            written.Content.Bytes.ToArray()
        );
    }

    [Fact]
    public async Task APolicyWithARuleThatDeniesIsLeftToAPerson()
    {
        var policy = Policy(
            Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write", "complete")),
            Rule("2", PolicyEffect.Deny, null, Actions("write"))
        );

        var run = await Run(policy);

        Assert.Equal(policy, run.Text(AppPaths.Policy));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("policy.verifyOwnerGrant", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal(
            [new Evidence(AppPath.Parse(AppPaths.Policy), 48, "urn:altinn:example:ruleid:2")],
            finding.Evidence
        );
        Assert.Contains("read, write, complete", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAProcessARuleAtAnEndEventDoesNotCountAndIsLeftToAPerson()
    {
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceEndEvent("EndEvent_1"))),
                Actions("complete")
            )
        );
        var app = TestApp.Empty().WithFile(AppPaths.Policy, policy).WithFile(AppPaths.Metadata, Metadata);

        var run = await UpgradeRun.Of(app, new ServiceOwnerPolicy());

        var step = run.Step(Id);
        Assert.Equal(["policy.checkEndEvents", "policy.addedOwnerGrant"], step.Findings.Select(f => f.Code));
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(AppPaths.Process)),
                new Evidence(AppPath.Parse(AppPaths.Policy), 4, "urn:altinn:example:ruleid:1"),
            ],
            step.Findings[0].Evidence
        );
        Assert.EndsWith(
            Added("2", "ttd", "myapp", "read", "write", "complete") + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ARuleAtAnEndEventTheProcessDoesNotHaveDoesNotCount()
    {
        var policy = Policy(
            Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write")),
            Rule(
                "2",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceEndEvent("EndEvent_99"))),
                Actions("complete")
            )
        );

        var run = await Run(policy);

        Assert.EndsWith(
            Added("3", "ttd", "myapp", "complete") + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ARuleThatCannotBeReadIsLeftOutAndTheCheckSaysSo()
    {
        var unreadable = Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write", "complete"))
            .Replace(" Effect=\"Permit\"", "", StringComparison.Ordinal);
        var policy = Policy(unreadable);
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Policy, policy)
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, Process(Task("Task_1", "data")));

        var run = await UpgradeRun.Of(app, new PolicyRules(), new ServiceOwnerPolicy());

        var check = Assert.Single(run.Step("app.policyRules").Findings);
        Assert.Equal(("file.unreadablePart", "/Policy/Rule[1]/@Effect"), (check.Code, check.Evidence[0].Symbol));
        Assert.Equal("policy.addedOwnerGrant", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task AnAppWithoutAPolicyIsWarnedAbout()
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Metadata, Metadata), new ServiceOwnerPolicy());

        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("policy.missingOwnerPolicy", FindingKind.Warning), (finding.Code, finding.Kind));
    }

    [Fact]
    public async Task APolicyThatIsNotAnXacml3PolicyBlocksTheMigration()
    {
        var run = await Run("<Policy xmlns=\"urn:oasis:names:tc:xacml:2.0:policy:schema:os\" />");

        Assert.Equal("file.unreadablePart", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
    }

    [Theory]
    [InlineData("signing")]
    [InlineData("payment")]
    [InlineData("confirmation")]
    [InlineData("pdfIfRequested")]
    public async Task AnyTaskTypeNeedsNothingBeyondTheBaseline(string taskType)
    {
        var policy = Policy(
            Rule("1", AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write", "complete"))
        );

        AssertUnchanged(await Run(policy, process: Process(Task("Task_1", "data"), Task("Task_2", taskType))), policy);
    }

    [Fact]
    public async Task NonUtf8PolicyBlocksTheMigrationAndLeavesTheBytesUntouched()
    {
        var policy = Policy(Rule("1", AnyOf(AllOf(SubjectRole("dæglig"))), AppResource(), Actions("read")));
        var bytes = Encoding.Latin1.GetBytes(policy);
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Policy, bytes)
            .WithFile(AppPaths.Metadata, Metadata)
            .WithFile(AppPaths.Process, Process(Task("Task_1", "data")));

        var run = await UpgradeRun.Of(app, new ServiceOwnerPolicy());

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(bytes, run.Result.Find(AppPath.Parse(AppPaths.Policy))?.Content.Bytes.ToArray());
    }

    [Fact]
    public async Task CommentedObligationsAreIgnoredWhenAddingTheOwnerRule()
    {
        var comment =
            "  <!-- disabled while testing:\n  <xacml:ObligationExpressions>\n  </xacml:ObligationExpressions>\n  -->";
        var policy = Policy(Rule("1", AnyOf(AllOf(SubjectRole("dagl"))), AppResource(), Actions("read")), comment);

        var run = await Run(policy);

        Assert.Equal(
            Policy(
                Rule("1", AnyOf(AllOf(SubjectRole("dagl"))), AppResource(), Actions("read")),
                comment,
                Added("2", "ttd", "myapp", "read", "write", "complete")
            ),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task AnUnreadableProcessBlocksTheMigration()
    {
        var policy = Policy(
            Rule(
                "1",
                AnyOf(AllOf(SubjectOrg("ttd"))),
                AnyOf(AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceEndEvent("EndEvent_1"))),
                Actions("complete")
            )
        );

        var run = await Run(policy, process: "<invalid");

        Assert.Equal("file.unreadable", Assert.Single(run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, run.Step(Id).Status);
        Assert.Equal(policy, run.Text(AppPaths.Policy));
    }
}
