using Altinn.App.Analyzers.Authorization;
using Altinn.App.Analyzers.Tests.Fixtures;
using Microsoft.CodeAnalysis;

namespace Altinn.App.Analyzers.Tests.Authorization;

public class ServiceOwnerPolicyUtilsTests
{
    private const string PolicyPath = "/repo/App/config/authorization/policy.xml";
    private const string ProcessPath = "/repo/App/config/process/process.bpmn";
    private const string MetadataPath = "/repo/App/config/applicationmetadata.json";

    private const string MissingGrant = "ALTINNAPP0800";
    private const string NotVerifiable = "ALTINNAPP0801";

    [Fact]
    public void Standard_Org_Rules_Satisfy_A_Data_Only_Process()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.StandardOrgRules),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Policy_Granting_Only_End_Users_Is_Missing_Read_And_Write()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.RoleRule("read", "write", "delete", "instantiate")),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.Equal(["read", "write"], Actions(diagnostics, MissingGrant));
        await Verify(diagnostics);
    }

    [Fact]
    public void An_End_Event_Scoped_Complete_Grant_Covers_OnProcessEnd_Confirm()
    {
        // How the standard policy template grants it: 'complete' only happens at an end event.
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.StandardOrgRules),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(Confirm)
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void A_Complete_Grant_Scoped_To_A_Nonexistent_End_Event_Does_Not()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(
                PolicyFixtures.OrgRule(["read", "write"]),
                PolicyFixtures.OrgRule(["complete"], endEvent: "RenamedEndEvent")
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(Confirm)
        );

        Assert.Equal(["complete"], Actions(diagnostics, MissingGrant));
    }

    [Fact]
    public async Task AutoDeleteOnProcessEnd_Needs_Delete()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.StandardOrgRules),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(AutoDelete)
        );

        Assert.Equal(["delete"], Actions(diagnostics, MissingGrant));
        await Verify(diagnostics);
    }

    [Fact]
    public void Deny_Rules_Make_The_Whole_Analysis_Inconclusive()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.RoleRule("read"), PolicyFixtures.OrgRule(["read"], effect: "Deny")),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NotVerifiable, diagnostic.Id);
        Assert.Contains("Deny rules", diagnostic.GetMessage());
    }

    [Fact]
    public async Task A_Grant_Behind_A_Condition_Is_Inconclusive_Not_Missing()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(["read", "write"], condition: true)),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.All(diagnostics, d => Assert.Equal(NotVerifiable, d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Warning, d.Severity));
        await Verify(diagnostics);
    }

    [Fact]
    public void Baseline_Granted_Only_Per_Task_Is_Inconclusive_Not_Missing()
    {
        // The app reads and writes outside any task too, but a per-task grant might still cover
        // everything this particular app does - not something to fail a build over.
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(["read", "write"], task: "Task_1")),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.All(diagnostics, d => Assert.Equal(NotVerifiable, d.Id));
        Assert.Equal(["read", "write"], Actions(diagnostics, NotVerifiable));
    }

    [Fact]
    public void A_Case_Mismatched_Grant_Under_String_Equal_Does_Not_Satisfy()
    {
        // XACML's string-equal is case-sensitive, so Storage would reject this grant. Reading it
        // leniently would pass the build and leave the app to 403 at runtime - the very outcome this
        // rule exists to prevent.
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(["READ", "WRITE"], matchId: PolicyFixtures.StringEqual)),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.Equal(["read", "write"], Actions(diagnostics, MissingGrant));
    }

    [Fact]
    public void A_Case_Mismatched_Grant_Under_String_Equal_Ignore_Case_Does_Satisfy()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(
                PolicyFixtures.OrgRule(["READ", "WRITE"], matchId: PolicyFixtures.StringEqualIgnoreCase)
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void An_Unmodelled_Match_Function_Is_Inconclusive_Not_Missing()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(
                PolicyFixtures.OrgRule(
                    ["read", "write"],
                    matchId: "urn:oasis:names:tc:xacml:1.0:function:string-regexp-match"
                )
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.All(diagnostics, d => Assert.Equal(NotVerifiable, d.Id));
    }

    [Theory]
    [MemberData(nameof(PolicyTargetsThatApplyToTheAppOwner))]
    public void A_Policy_Target_That_Applies_To_The_App_Owner_Request_Changes_Nothing(string target)
    {
        var diagnostics = Collect(
            PolicyFixtures.PolicyWithTarget(target, PolicyFixtures.StandardOrgRules),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(Confirm)
        );

        Assert.Empty(diagnostics);
    }

    public static TheoryData<string> PolicyTargetsThatApplyToTheAppOwner =>
        [
            PolicyFixtures.Target(
                PolicyFixtures.AnyOfResource("urn:altinn:org", PolicyFixtures.Org),
                PolicyFixtures.AnyOfResource("urn:altinn:app", PolicyFixtures.App)
            ),
            PolicyFixtures.Target(PolicyFixtures.AnyOfActions("read", "write", "complete", "instantiate")),
            PolicyFixtures.Target(PolicyFixtures.AnyOfSubject("urn:altinn:org", "[org]")),
        ];

    [Fact]
    public async Task A_Policy_Target_That_Leaves_Out_An_Action_Is_Missing_That_Action()
    {
        // A rule applies only to a request the policy's own Target applies to, so the rule below
        // grants 'read' and nothing else.
        var diagnostics = Collect(
            PolicyFixtures.PolicyWithTarget(
                PolicyFixtures.Target(PolicyFixtures.AnyOfActions("read", "instantiate")),
                PolicyFixtures.OrgRule(["read", "write", "delete"])
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(AutoDelete)
        );

        Assert.All(diagnostics, d => Assert.Equal(MissingGrant, d.Id));
        Assert.Equal(["write", "delete"], Actions(diagnostics, MissingGrant));
        await Verify(diagnostics);
    }

    [Fact]
    public void A_Policy_Target_For_Another_Subject_Is_Missing_Every_Action()
    {
        var diagnostics = Collect(
            PolicyFixtures.PolicyWithTarget(
                PolicyFixtures.Target(PolicyFixtures.AnyOfSubject("urn:altinn:rolecode", "dagl")),
                PolicyFixtures.StandardOrgRules
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.All(diagnostics, d => Assert.Equal(MissingGrant, d.Id));
        Assert.Equal(["read", "write"], Actions(diagnostics, MissingGrant));
    }

    [Theory]
    [InlineData("urn:example:environment", "production", PolicyFixtures.StringEqual)]
    [InlineData("urn:altinn:task", "Task_1", PolicyFixtures.StringEqual)]
    [InlineData("urn:altinn:app", ".*", "urn:oasis:names:tc:xacml:1.0:function:string-regexp-match")]
    public void A_Policy_Target_The_Analysis_Cannot_Decide_Is_Inconclusive_Not_Missing(
        string attributeId,
        string value,
        string matchId
    )
    {
        var diagnostics = Collect(
            PolicyFixtures.PolicyWithTarget(
                PolicyFixtures.Target(PolicyFixtures.AnyOfResource(attributeId, value, matchId)),
                PolicyFixtures.OrgRule(["read", "write"])
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        Assert.All(diagnostics, d => Assert.Equal(NotVerifiable, d.Id));
        Assert.Equal(["read", "write"], Actions(diagnostics, NotVerifiable));
        Assert.All(diagnostics, d => Assert.Contains("the <Target> of the <Policy> element", d.GetMessage()));
    }

    [Fact]
    public void An_Undecidable_Policy_Target_Does_Not_Hide_A_Grant_No_Rule_Makes()
    {
        var diagnostics = Collect(
            PolicyFixtures.PolicyWithTarget(
                PolicyFixtures.Target(PolicyFixtures.AnyOfResource("urn:example:environment", "production")),
                PolicyFixtures.OrgRule(["read"]),
                PolicyFixtures.OrgRule(["write"], condition: true)
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(AutoDelete)
        );

        Assert.Equal(["delete"], Actions(diagnostics, MissingGrant));
        Assert.Equal(["read", "write"], Actions(diagnostics, NotVerifiable));
        var write = diagnostics.Single(d => d.GetMessage().Contains("[write]", StringComparison.Ordinal));
        Assert.Contains("a rule this analysis cannot decide statically", write.GetMessage());
    }

    [Fact]
    public void An_End_Event_Scoped_Policy_Target_Is_Inconclusive_Without_A_Readable_Process()
    {
        var diagnostics = Collect(
            PolicyFixtures.PolicyWithTarget(
                PolicyFixtures.Target(PolicyFixtures.AnyOfResource("urn:altinn:end-event", ProcessFixtures.EndEventId)),
                PolicyFixtures.OrgRule(["complete"])
            ),
            "<bpmn:definitions",
            metadata: Metadata(Confirm)
        );

        Assert.Equal(["read", "write"], Actions(diagnostics, MissingGrant));
        var complete = Assert.Single(diagnostics, d => d.Id == NotVerifiable);
        Assert.Contains("process.bpmn is missing or could not be parsed", complete.GetMessage());
    }

    [Fact]
    public void An_Unreadable_Policy_Is_Inconclusive()
    {
        var diagnostics = Collect("<xacml:Policy><not-closed>", ProcessFixtures.Process());

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NotVerifiable, diagnostic.Id);
    }

    [Fact]
    public void A_Policy_Element_Outside_The_Xacml_Namespace_Is_Inconclusive()
    {
        // Reading a non-XACML-3.0 document with XACML 3.0 element names is guesswork in both
        // directions: a document with no rules at all would look like a policy granting nothing,
        // and an XACML 2.0 policy (whose target is Subjects/Resources/Actions, not AnyOf) would look
        // like one whose every rule applies to every request.
        var diagnostics = Collect(
            """
            <?xml version="1.0" encoding="utf-8"?>
            <Policy xmlns="urn:example:not-xacml">
              <Rule Effect="Permit" />
            </Policy>
            """,
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NotVerifiable, diagnostic.Id);
    }

    [Fact]
    public void The_Xacml_Namespace_Is_Recognised_When_Declared_Without_A_Prefix()
    {
        // Only the namespace URI matters, not how a document happens to bind it.
        var policy = PolicyFixtures
            .Policy(PolicyFixtures.StandardOrgRules)
            .Replace("xmlns:xacml=", "xmlns=", StringComparison.Ordinal)
            .Replace("<xacml:", "<", StringComparison.Ordinal)
            .Replace("</xacml:", "</", StringComparison.Ordinal);

        var diagnostics = Collect(policy, ProcessFixtures.Process(new ProcessTask("Task_1", "data")));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void An_Org_Placeholder_Beside_A_Substituted_App_Value_Is_Still_Read_Correctly()
    {
        // A hand-edited policy can mix the two conventions. Treating them as a pair would compare
        // 'myapp' against '[APP]', fail the resource match, and report grants the policy plainly
        // makes as missing.
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(["read", "write"], org: "[ORG]", app: "myapp")),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(id: "ttd/myapp")
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void An_App_Placeholder_Beside_A_Substituted_Org_Value_Is_Still_Read_Correctly()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(["read", "write"], org: "ttd", app: "[APP]")),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(id: "ttd/myapp")
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void An_End_Event_Scope_Declared_With_An_Unmodelled_Match_Function_Is_Inconclusive()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(
                PolicyFixtures.OrgRule(["read", "write"]),
                PolicyFixtures.OrgRule(
                    ["complete"],
                    endEvent: "EndEvent.*",
                    endEventMatchId: "urn:oasis:names:tc:xacml:1.0:function:string-regexp-match"
                )
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(Confirm)
        );

        Assert.All(diagnostics, d => Assert.Equal(NotVerifiable, d.Id));
        Assert.Equal(["complete"], Actions(diagnostics, NotVerifiable));
    }

    [Fact]
    public void An_End_Event_Outside_The_Bpmn_Namespace_Is_Ignored()
    {
        // The app runtime binds to the BPMN namespace, so it never reaches a vendor's end event, and a
        // 'complete' grant scoped to one grants nothing.
        var diagnostics = Collect(
            PolicyFixtures.Policy(
                PolicyFixtures.OrgRule(["read", "write"]),
                PolicyFixtures.OrgRule(["complete"], endEvent: "VendorEnd_1")
            ),
            """
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL"
                              xmlns:foo="urn:example:vendor">
              <bpmn:process id="Process_1">
                <foo:endEvent id="VendorEnd_1" />
              </bpmn:process>
            </bpmn:definitions>
            """,
            metadata: Metadata(Confirm)
        );

        Assert.Equal(["complete"], Actions(diagnostics, MissingGrant));
    }

    [Theory]
    [InlineData(new[] { "read", "write", "complete" }, new string[0])]
    [InlineData(new[] { "read", "write" }, new[] { "complete" })]
    public void An_Unreadable_Process_Leaves_Complete_Decidable_Without_An_End_Event_Scope(
        string[] granted,
        string[] missing
    )
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(granted)),
            "<bpmn:definitions",
            metadata: Metadata(Confirm)
        );

        Assert.Equal(missing.Select(_ => MissingGrant), diagnostics.Select(d => d.Id));
        Assert.Equal(missing, Actions(diagnostics, MissingGrant));
    }

    [Theory]
    [InlineData("<bpmn:definitions")]
    [InlineData(null)]
    public void A_Complete_Grant_Scoped_To_An_End_Event_Is_Inconclusive_Without_A_Readable_Process(string? process)
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(
                PolicyFixtures.OrgRule(["read", "write"]),
                PolicyFixtures.OrgRule(["complete"], endEvent: ProcessFixtures.EndEventId)
            ),
            process,
            metadata: Metadata(Confirm)
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NotVerifiable, diagnostic.Id);
        Assert.Equal(["complete"], Actions(diagnostics, NotVerifiable));
        Assert.Contains("process.bpmn is missing or could not be parsed", diagnostic.GetMessage());
    }

    [Fact]
    public void An_Unreadable_Process_Is_Not_Blamed_For_A_Complete_Grant_Behind_A_Condition()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(
                PolicyFixtures.OrgRule(["read", "write"]),
                PolicyFixtures.OrgRule(["complete"], condition: true)
            ),
            "<bpmn:definitions",
            metadata: Metadata(Confirm)
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NotVerifiable, diagnostic.Id);
        Assert.Equal(["complete"], Actions(diagnostics, NotVerifiable));
        Assert.DoesNotContain("process.bpmn", diagnostic.GetMessage());
    }

    [Fact]
    public void A_Readable_Process_Is_Not_Blamed_For_An_End_Event_Scoped_Grant_Behind_A_Condition()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(
                PolicyFixtures.OrgRule(["read", "write"]),
                PolicyFixtures.OrgRule(["complete"], endEvent: ProcessFixtures.EndEventId, condition: true)
            ),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(Confirm)
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(NotVerifiable, diagnostic.Id);
        Assert.Equal(["complete"], Actions(diagnostics, NotVerifiable));
        Assert.DoesNotContain("process.bpmn", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("\"OnProcessEnd\": { \"Confirm\": true }", "complete")]
    [InlineData("\"AutoDeleteOnProcessEnd\": true", "delete")]
    public void Process_End_Settings_Are_Read_Case_Insensitively(string setting, string action)
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(["read", "write"])),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(setting)
        );

        Assert.Equal([MissingGrant], diagnostics.Select(d => d.Id));
        Assert.Equal([action], Actions(diagnostics, MissingGrant));
    }

    [Theory]
    [InlineData("\"onProcessEnd\": { \"confirm\": false }")]
    [InlineData("\"onProcessEnd\": {}")]
    [InlineData("\"onProcessEnd\": { \"confirm\": \"true\" }")]
    [InlineData("\"onProcessEnd\": true")]
    public void Only_A_Boolean_True_Confirm_Needs_Complete(string setting)
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(["read", "write"])),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(setting)
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Without_A_Policy_File_Nothing_Is_Reported()
    {
        var diagnostics = new List<Diagnostic>();
        ServiceOwnerPolicyUtils.CollectPolicyDiagnostics(
            policyFile: null,
            processFile: new InMemoryAdditionalText(ProcessPath, ProcessFixtures.Process()),
            metadataFile: null,
            CancellationToken.None,
            diagnostics
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void The_Org_Comes_From_Application_Metadata_When_The_Policy_Has_No_Placeholders()
    {
        // The policy grants 'ttd', but this app belongs to 'brg' - a cross-org rule is not a grant
        // to this app's owner.
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.OrgRule(["read", "write"], org: "ttd", app: "some-app")),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data")),
            metadata: Metadata(id: "brg/other-app")
        );

        Assert.Equal(["read", "write"], Actions(diagnostics, MissingGrant));
        Assert.All(diagnostics, d => Assert.Contains("'brg'", d.GetMessage()));
    }

    [Fact]
    public void Diagnostics_Point_At_The_Policy_Document_Element()
    {
        var diagnostics = Collect(
            PolicyFixtures.Policy(PolicyFixtures.RoleRule("read")),
            ProcessFixtures.Process(new ProcessTask("Task_1", "data"))
        );

        var policy = PolicyFixtures.Policy(PolicyFixtures.RoleRule("read"));
        var location = diagnostics[0].Location;
        Assert.Equal(PolicyPath, location.GetLineSpan().Path);
        // The span covers the document element's opening tag, so an editor squiggles the policy
        // itself rather than an arbitrary offset.
        Assert.Equal("<xacml:Policy", policy.Substring(location.SourceSpan.Start, location.SourceSpan.Length));
    }

    /// <summary>
    /// The actions named by the diagnostics of the given id. Both messages render them as
    /// <c>action(s) [a, b]</c>; the org is also bracketed, so the marker matters.
    /// </summary>
    private static string[] Actions(List<Diagnostic> diagnostics, string id)
    {
        const string marker = "action(s) [";
        return diagnostics
            .Where(d => d.Id == id)
            .Select(d => d.GetMessage())
            .Select(m => m.Substring(m.IndexOf(marker, StringComparison.Ordinal) + marker.Length))
            .Select(m => m.Substring(0, m.IndexOf(']')))
            .SelectMany(a => a.Split(", "))
            .Distinct()
            .ToArray();
    }

    private const string Confirm = "\"onProcessEnd\": { \"confirm\": true }";

    private const string AutoDelete = "\"autoDeleteOnProcessEnd\": true";

    /// <param name="setting">One more property of the metadata object, such as <see cref="Confirm"/>.</param>
    /// <param name="id">The app's <c>org/app</c>.</param>
    private static string Metadata(string? setting = null, string id = "ttd/app") =>
        $$"""
            {
              "id": "{{id}}",
              "org": "{{id.Split('/')[0]}}",
              {{(setting is null ? "" : setting + ",")}}
              "dataTypes": []
            }
            """;

    private static List<Diagnostic> Collect(string policy, string? process = null, string? metadata = null)
    {
        var diagnostics = new List<Diagnostic>();
        ServiceOwnerPolicyUtils.CollectPolicyDiagnostics(
            new InMemoryAdditionalText(PolicyPath, policy),
            process is null ? null : new InMemoryAdditionalText(ProcessPath, process),
            new InMemoryAdditionalText(MetadataPath, metadata ?? Metadata()),
            CancellationToken.None,
            diagnostics
        );
        return diagnostics;
    }
}
