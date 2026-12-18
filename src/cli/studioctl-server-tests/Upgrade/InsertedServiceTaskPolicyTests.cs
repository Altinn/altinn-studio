using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.PolicyText;

namespace Studioctl.Tests.Upgrade;

public sealed class InsertedServiceTaskPolicyTests
{
    private const string Id = "app.insertedServiceTaskPolicy";

    // Task_1 followed by its PDF and eFormidling service tasks, then Task_2.
    private static string ProcessWithServiceTasks(bool withEFormidling = true) =>
        Process(
            Task("Task_1", "data"),
            Task("PdfTask_Task_1", "pdf", "serviceTask"),
            withEFormidling ? Task("EFormidlingTask_Task_1", "eFormidling", "serviceTask") : Task("Task_3", "data"),
            Task("Task_2", "data")
        );

    private static Task<UpgradeRun> Run(string policy, string? process = null) =>
        UpgradeRun.Of(
            TestApp
                .Empty()
                .WithFile(AppPaths.Policy, policy)
                .WithFile(AppPaths.Process, process ?? ProcessWithServiceTasks()),
            new InsertedServiceTaskPolicy()
        );

    private static string Users() => AnyOf(AllOf(SubjectRole("dagl")), AllOf(SubjectRole("priv")));

    private static string TaskResource(string task, string org = "ttd", string app = "myapp") =>
        AllOf(ResourceOrg(org), ResourceApp(app), ResourceTask(task));

    private static string EndEventResource(string endEvent) =>
        AllOf(ResourceOrg("ttd"), ResourceApp("myapp"), ResourceEndEvent(endEvent));

    // The rule every policy has for the service owner, which never counts as one for users.
    private static string OrgRule(string id) =>
        Rule(id, AnyOf(AllOf(SubjectOrg("ttd"))), AppResource(), Actions("read", "write", "complete"));

    private static string ServiceTasks(string org = "ttd", string app = "myapp") =>
        AnyOf(TaskResource("PdfTask_Task_1", org, app), TaskResource("EFormidlingTask_Task_1", org, app));

    // The rule the migration adds, as Altinn Studio would write it.
    private static string Added(string id, string sourceRuleId, string actions, params string[] anyOfs) =>
        Rule(
            id,
            PolicyEffect.Permit,
            $"Rule added by the v8 to v9 upgrade: gives the subjects of rule urn:altinn:example:ruleid:{sourceRuleId} the right to {actions} in the service tasks the upgrade inserted after a task that rule covers.",
            anyOfs
        );

    private static void AssertUnchanged(UpgradeRun run, string policy)
    {
        Assert.Equal(policy, run.Text(AppPaths.Policy));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task ARuleForUsersInATaskGetsARuleForTheServiceTasksAfterIt()
    {
        var policy = Policy(
            OrgRule("1"),
            Rule("2", Users(), AnyOf(TaskResource("Task_1"), EndEventResource("EndEvent_1")), Actions("read", "write")),
            Rule("3", Users(), AnyOf(TaskResource("Task_2")), Actions("read", "write")),
            // A rule for the service owner in a task is for the service-owner migration.
            Rule("4", AnyOf(AllOf(SubjectOrg("ttd"))), AnyOf(TaskResource("Task_1")), Actions("read"))
        );

        var run = await Run(policy);

        Assert.Equal(
            Policy(
                OrgRule("1"),
                Rule(
                    "2",
                    Users(),
                    AnyOf(TaskResource("Task_1"), EndEventResource("EndEvent_1")),
                    Actions("read", "write")
                ),
                Rule("3", Users(), AnyOf(TaskResource("Task_2")), Actions("read", "write")),
                Rule("4", AnyOf(AllOf(SubjectOrg("ttd"))), AnyOf(TaskResource("Task_1")), Actions("read")),
                Added("5", "2", "read, write", Users(), ServiceTasks(), Actions("read", "write"))
            ),
            run.Text(AppPaths.Policy)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("policy.addedTaskGrants", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(AppPaths.Policy), 48, "urn:altinn:example:ruleid:2"),
                new Evidence(AppPath.Parse(AppPaths.Process), 5, "PdfTask_Task_1"),
                new Evidence(AppPath.Parse(AppPaths.Process), 6, "EFormidlingTask_Task_1"),
            ],
            finding.Evidence
        );
        Assert.StartsWith(
            "Added rule urn:altinn:example:ruleid:5 to App/config/authorization/policy.xml, which gives the subjects of rule urn:altinn:example:ruleid:2 read, write in PdfTask_Task_1, EFormidlingTask_Task_1",
            finding.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task TheServiceTasksKeepSeparateSubjectGroups()
    {
        var package = AnyOf(
            AllOf(
                Match(PolicyMatch.StringEqual, "example", "urn:altinn:accesspackage", PolicyAttributes.SubjectCategory)
            )
        );
        var source = Rule("1", Users(), package, AnyOf(TaskResource("Task_1")), Actions("read", "write"));

        var run = await Run(Policy(source));

        Assert.Equal(
            Policy(source, Added("2", "1", "read, write", Users(), package, ServiceTasks(), Actions("read", "write"))),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task ARuleForUsersInEveryTaskLeavesThePolicyAsItIs()
    {
        var policy = Policy(
            Rule("1", Users(), AppResource(), Actions("read", "write", "instantiate")),
            OrgRule("2"),
            Rule("3", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write", "confirm"))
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

        AssertUnchanged(await Run(policy), policy);
    }

    [Fact]
    public async Task OnlyWhatNoRuleGivesInEveryTaskIsGiven()
    {
        var policy = Policy(
            Rule("1", Users(), AppResource(), Actions("read", "instantiate")),
            Rule("2", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write"))
        );

        var run = await Run(policy, ProcessWithServiceTasks(withEFormidling: false));

        Assert.Equal(
            Policy(
                Rule("1", Users(), AppResource(), Actions("read", "instantiate")),
                Rule("2", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")),
                Added("3", "2", "write", Users(), AnyOf(TaskResource("PdfTask_Task_1")), Actions("write"))
            ),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task NoOtherActionOfTheRuleIsGiven()
    {
        var policy = Policy(
            Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write", "confirm")),
            OrgRule("2")
        );

        var run = await Run(policy);

        Assert.Equal(
            Policy(
                Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write", "confirm")),
                OrgRule("2"),
                Added("3", "1", "read, write", Users(), ServiceTasks(), Actions("read", "write"))
            ),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task TheNewRuleNamesTheOrgAndTheAppAsTheRuleItFollowsDoes()
    {
        var oneLine = Rule("1", Users(), AnyOf(TaskResource("Task_1", "[ORG]", "[APP]")), Actions("read", "write"))
            .Replace("\n", "", StringComparison.Ordinal);
        var policy = Policy(oneLine);

        var run = await Run(policy);

        Assert.Equal(
            Policy(
                oneLine,
                Added("2", "1", "read, write", Users(), ServiceTasks("[ORG]", "[APP]"), Actions("read", "write"))
            ),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task AServiceTaskARuleForTheSameSubjectsCoversIsLeftOut()
    {
        var policy = Policy(
            Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")),
            Rule("2", Users(), AnyOf(TaskResource("PdfTask_Task_1")), Actions("read", "write")),
            Rule("3", AnyOf(AllOf(SubjectRole("regna"))), AnyOf(TaskResource("Task_1")), Actions("read", "sign"))
        );

        var run = await Run(policy);

        Assert.EndsWith(
            Added(
                "4",
                "1",
                "read, write",
                Users(),
                AnyOf(TaskResource("EFormidlingTask_Task_1")),
                Actions("read", "write")
            )
                + "\n"
                + Added("5", "3", "read", AnyOf(AllOf(SubjectRole("regna"))), ServiceTasks(), Actions("read"))
                + "\n</xacml:Policy>",
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
        Assert.Equal(2, run.Step(Id).Findings.Count);
    }

    [Fact]
    public async Task APolicyWithARuleThatDeniesIsLeftToAPerson()
    {
        var policy = Policy(
            Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")),
            Rule("2", PolicyEffect.Deny, null, Actions("delete"))
        );

        var run = await Run(policy);

        Assert.Equal(policy, run.Text(AppPaths.Policy));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("policy.extendUserRules", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal(
            ["urn:altinn:example:ruleid:2", "Task_1", "PdfTask_Task_1", "EFormidlingTask_Task_1"],
            finding.Evidence.Select(evidence => evidence.Symbol)
        );
        Assert.Contains("Task_1 -> PdfTask_Task_1, EFormidlingTask_Task_1", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APolicyWithARuleWithAConditionIsLeftToAPerson()
    {
        var policy = Policy(ConditionalRule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")));

        var run = await Run(policy);

        Assert.Equal(policy, run.Text(AppPaths.Policy));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("policy.extendUserRules", finding.Code);
        Assert.Contains("condition", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARuleForATaskOutsideTheOrgAndTheAppIsLeftToAPerson()
    {
        var policy = Policy(Rule("1", Users(), AnyOf(AllOf(ResourceTask("Task_1"))), Actions("read", "write")));

        var run = await Run(policy);

        Assert.Equal(policy, run.Text(AppPaths.Policy));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("policy.extendUserRules", finding.Code);
        Assert.Contains("more or less than the org and the app", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRuleGoesInAsAnElementAndNotIntoACommentAfterTheRules()
    {
        var comment = "  <!-- disabled\n  <xacml:ObligationExpressions>\n  </xacml:ObligationExpressions>\n  -->";
        var policy = Policy(Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read")), comment);

        var run = await Run(policy);

        Assert.Equal(
            Policy(
                Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read")),
                comment,
                Added("2", "1", "read", Users(), ServiceTasks(), Actions("read"))
            ),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task AProcessWithoutServiceTasksAfterATaskLeavesThePolicyAsItIs()
    {
        var policy = Policy(Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")));

        AssertUnchanged(await Run(policy, Process(Task("Task_1", "data"), Task("pdf", "pdf", "serviceTask"))), policy);
    }

    [Fact]
    public async Task TheByteOrderMarkAndLineBreaksOfThePolicyAreKept()
    {
        var policy = Policy(Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")))
            .ReplaceLineEndings("\r\n");
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Policy, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(policy)])
            .WithFile(AppPaths.Process, ProcessWithServiceTasks());

        var run = await UpgradeRun.Of(app, new InsertedServiceTaskPolicy());

        var expected = Policy(
                Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")),
                Added("2", "1", "read, write", Users(), ServiceTasks(), Actions("read", "write"))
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
    public async Task WithTheServiceOwnerMigrationBeforeItTheRulesAreNumberedInTurn()
    {
        var policy = Policy(Rule("1", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")));
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Policy, policy)
            .WithFile(AppPaths.Metadata, """{"id":"ttd/myapp"}""")
            .WithFile(AppPaths.Process, ProcessWithServiceTasks());

        var run = await UpgradeRun.Of(app, new ServiceOwnerPolicy(), new InsertedServiceTaskPolicy());

        var text = run.Text(AppPaths.Policy);
        Assert.Contains(
            "ruleid:2\" Effect=\"Permit\">\n    <xacml:Description>Rule added by the v8 to v9 upgrade: gives the app owner",
            text,
            StringComparison.Ordinal
        );
        Assert.EndsWith(
            Added("3", "1", "read, write", Users(), ServiceTasks(), Actions("read", "write")) + "\n</xacml:Policy>",
            text,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ExtendsUserRulesToTheEFormidlingTaskInsertedByEFormidlingServiceTasks()
    {
        var policy = Policy(OrgRule("1"), Rule("2", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")));
        var process = """
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process">
              <bpmn:process id="p">
                <bpmn:startEvent id="StartEvent_1" />
                <bpmn:task id="Task_1"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:task>
                <bpmn:endEvent id="EndEvent_1" />
                <bpmn:sequenceFlow id="Flow_start" sourceRef="StartEvent_1" targetRef="Task_1" />
                <bpmn:sequenceFlow id="Flow_end" sourceRef="Task_1" targetRef="EndEvent_1" />
              </bpmn:process>
            </bpmn:definitions>
            """;
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                """
                {
                  "id": "ttd/myapp",
                  "org": "ttd",
                  "eFormidling": {
                    "receiver": "910075918",
                    "sendAfterTaskId": "Task_1",
                    "process": "urn:no:difi:profile:arkivmelding:administrasjon:ver1.0",
                    "standard": "urn:no:difi:arkivmelding:xsd::arkivmelding",
                    "typeVersion": "2.0",
                    "type": "arkivmelding",
                    "securityLevel": 3,
                    "dataTypes": []
                  },
                  "dataTypes": []
                }
                """
            )
            .WithFile(AppPaths.Process, process)
            .WithFile(AppPaths.Policy, policy);

        var run = await UpgradeRun.Of(app, new EFormidlingServiceTasks(), new InsertedServiceTaskPolicy());

        Assert.Contains(
            Added(
                "3",
                "2",
                "read, write",
                Users(),
                AnyOf(TaskResource("EFormidlingTask_Task_1")),
                Actions("read", "write")
            ),
            run.Text(AppPaths.Policy),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ARoleWithWholeAppAccessDoesNotHideGrantsNeededByATaskOnlyRole()
    {
        var dagl = AnyOf(AllOf(SubjectRole("dagl")));
        var priv = AnyOf(AllOf(SubjectRole("priv")));
        var policy = Policy(
            Rule("1", dagl, AnyOf(AllOf(ResourceApp("myapp"))), Actions("read")),
            Rule("2", priv, AnyOf(TaskResource("Task_1")), Actions("read", "write"))
        );

        var run = await Run(policy, ProcessWithServiceTasks(withEFormidling: false));

        Assert.Equal(
            Policy(
                Rule("1", dagl, AnyOf(AllOf(ResourceApp("myapp"))), Actions("read")),
                Rule("2", priv, AnyOf(TaskResource("Task_1")), Actions("read", "write")),
                Added("3", "2", "read, write", priv, AnyOf(TaskResource("PdfTask_Task_1")), Actions("read", "write"))
            ),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task OverlappingGrantsAcrossSeveralRolesAreJudgedPerRole()
    {
        var dagl = AnyOf(AllOf(SubjectRole("dagl")));
        var regna = AnyOf(AllOf(SubjectRole("regna")));
        var priv = AnyOf(AllOf(SubjectRole("priv")));
        var utinn = AnyOf(AllOf(SubjectRole("utinn")));
        var policy = Policy(
            // Whole app only: already covers the inserted service task.
            Rule("1", dagl, AppResource(), Actions("read")),
            // Whole app read plus task read/write: only write is missing on the inserted task.
            Rule("2", regna, AppResource(), Actions("read")),
            Rule("3", regna, AnyOf(TaskResource("Task_1")), Actions("read", "write")),
            // Task only: needs both read and write on the inserted task.
            Rule("4", priv, AnyOf(TaskResource("Task_1")), Actions("read", "write")),
            // Task read only: needs only read on the inserted task.
            Rule("5", utinn, AnyOf(TaskResource("Task_1")), Actions("read"))
        );

        var run = await Run(policy, ProcessWithServiceTasks(withEFormidling: false));

        Assert.Equal(
            Policy(
                Rule("1", dagl, AppResource(), Actions("read")),
                Rule("2", regna, AppResource(), Actions("read")),
                Rule("3", regna, AnyOf(TaskResource("Task_1")), Actions("read", "write")),
                Rule("4", priv, AnyOf(TaskResource("Task_1")), Actions("read", "write")),
                Rule("5", utinn, AnyOf(TaskResource("Task_1")), Actions("read")),
                Added("6", "3", "write", regna, AnyOf(TaskResource("PdfTask_Task_1")), Actions("write")),
                Added("7", "4", "read, write", priv, AnyOf(TaskResource("PdfTask_Task_1")), Actions("read", "write")),
                Added("8", "5", "read", utinn, AnyOf(TaskResource("PdfTask_Task_1")), Actions("read"))
            ),
            run.Text(AppPaths.Policy)
        );
    }

    [Fact]
    public async Task ARuleForSeveralRolesGetsEveryActionAnyOfThemLacks()
    {
        var dagl = AnyOf(AllOf(SubjectRole("dagl")));
        var priv = AnyOf(AllOf(SubjectRole("priv")));
        var partiallyCovered = Policy(
            Rule("1", dagl, AppResource(), Actions("read")),
            Rule("2", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write"))
        );

        var partialRun = await Run(partiallyCovered, ProcessWithServiceTasks(withEFormidling: false));

        Assert.Equal(
            Policy(
                Rule("1", dagl, AppResource(), Actions("read")),
                Rule("2", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")),
                Added("3", "2", "read, write", Users(), AnyOf(TaskResource("PdfTask_Task_1")), Actions("read", "write"))
            ),
            partialRun.Text(AppPaths.Policy)
        );

        var bothCovered = Policy(
            Rule("1", dagl, AppResource(), Actions("read")),
            Rule("2", priv, AppResource(), Actions("read")),
            Rule("3", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write"))
        );

        var bothRun = await Run(bothCovered, ProcessWithServiceTasks(withEFormidling: false));

        Assert.Equal(
            Policy(
                Rule("1", dagl, AppResource(), Actions("read")),
                Rule("2", priv, AppResource(), Actions("read")),
                Rule("3", Users(), AnyOf(TaskResource("Task_1")), Actions("read", "write")),
                Added("4", "3", "write", Users(), AnyOf(TaskResource("PdfTask_Task_1")), Actions("write"))
            ),
            bothRun.Text(AppPaths.Policy)
        );
    }
}
