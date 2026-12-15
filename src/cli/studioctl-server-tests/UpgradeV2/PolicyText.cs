using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>An authorization policy as Altinn Studio writes one, put together from its parts.</summary>
internal static class PolicyText
{
    private const string Header = """
        <?xml version="1.0" encoding="utf-8"?>
        <xacml:Policy xmlns:xacml="urn:oasis:names:tc:xacml:3.0:core:schema:wd-17" PolicyId="urn:altinn:policyid:1" Version="1.0" RuleCombiningAlgId="urn:oasis:names:tc:xacml:3.0:rule-combining-algorithm:deny-overrides">
          <xacml:Target />
        """;

    private const string Equal = "urn:oasis:names:tc:xacml:1.0:function:string-equal";
    private const string EqualIgnoringCase = "urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case";
    private const string Subject = "urn:oasis:names:tc:xacml:1.0:subject-category:access-subject";
    private const string Resource = "urn:oasis:names:tc:xacml:3.0:attribute-category:resource";

    public static string Policy(params string[] rules) =>
        Header + "\n" + string.Join("\n", rules) + "\n</xacml:Policy>";

    public static string Rule(string id, params string[] anyOfs) => Rule(id, PolicyEffect.Permit, null, anyOfs);

    public static string Rule(string id, PolicyEffect effect, string? description, params string[] anyOfs) =>
        $"  <xacml:Rule RuleId=\"urn:altinn:example:ruleid:{id}\" Effect=\"{effect}\">\n"
        + (description is null ? "" : $"    <xacml:Description>{description}</xacml:Description>\n")
        + "    <xacml:Target>\n"
        + string.Join("\n", anyOfs)
        + "\n    </xacml:Target>\n"
        + "  </xacml:Rule>";

    public static string AnyOf(params string[] allOfs) =>
        "      <xacml:AnyOf>\n" + string.Join("\n", allOfs) + "\n      </xacml:AnyOf>";

    public static string AllOf(params string[] matches) =>
        "        <xacml:AllOf>\n" + string.Join("\n", matches) + "\n        </xacml:AllOf>";

    public static string Match(string function, string value, string attributeId, string category) =>
        $"          <xacml:Match MatchId=\"{function}\">\n"
        + $"            <xacml:AttributeValue DataType=\"http://www.w3.org/2001/XMLSchema#string\">{value}</xacml:AttributeValue>\n"
        + $"            <xacml:AttributeDesignator AttributeId=\"{attributeId}\" Category=\"{category}\" DataType=\"http://www.w3.org/2001/XMLSchema#string\" MustBePresent=\"false\" />\n"
        + "          </xacml:Match>";

    public static string SubjectOrg(string org) => Match(EqualIgnoringCase, org, "urn:altinn:org", Subject);

    public static string SubjectRole(string role) => Match(EqualIgnoringCase, role, "urn:altinn:rolecode", Subject);

    public static string ResourceOrg(string org) => Match(Equal, org, "urn:altinn:org", Resource);

    public static string ResourceApp(string app) => Match(Equal, app, "urn:altinn:app", Resource);

    public static string ResourceTask(string task) => Match(Equal, task, "urn:altinn:task", Resource);

    public static string ResourceEndEvent(string endEvent) => Match(Equal, endEvent, "urn:altinn:end-event", Resource);

    public static string Action(string action) =>
        Match(
            EqualIgnoringCase,
            action,
            "urn:oasis:names:tc:xacml:1.0:action:action-id",
            "urn:oasis:names:tc:xacml:3.0:attribute-category:action"
        );

    public static string Actions(params string[] actions) => AnyOf([.. actions.Select(a => AllOf(Action(a)))]);

    public static string AppResource(string org = "ttd", string app = "myapp") =>
        AnyOf(AllOf(ResourceOrg(org), ResourceApp(app)));

    /// <summary>A rule with a condition, which the upgrade cannot tell the effect of.</summary>
    public static string ConditionalRule(string id, params string[] anyOfs) =>
        Rule(id, anyOfs)
            .Replace(
                "    </xacml:Target>\n",
                "    </xacml:Target>\n"
                    + "    <xacml:Condition>\n"
                    + "      <xacml:Apply FunctionId=\"urn:oasis:names:tc:xacml:1.0:function:string-equal\">\n"
                    + "        <xacml:AttributeValue DataType=\"http://www.w3.org/2001/XMLSchema#string\">x</xacml:AttributeValue>\n"
                    + "        <xacml:AttributeValue DataType=\"http://www.w3.org/2001/XMLSchema#string\">y</xacml:AttributeValue>\n"
                    + "      </xacml:Apply>\n"
                    + "    </xacml:Condition>\n",
                StringComparison.Ordinal
            );

    /// <summary>The process of an app: a start event, the tasks given, and an end event.</summary>
    public static string Process(params string[] tasks) =>
        "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\">\n"
        + "  <bpmn:process id=\"p\">\n"
        + "    <bpmn:startEvent id=\"StartEvent_1\" />\n"
        + string.Concat(tasks.Select(task => "    " + task + "\n"))
        + "    <bpmn:endEvent id=\"EndEvent_1\" />\n"
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    public static string Task(string id, string type, string element = "task") =>
        $"<bpmn:{element} id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>";
}
