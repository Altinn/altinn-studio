using System.Linq;
using System.Xml;
using Altinn.Studio.PolicyAdmin;
using Altinn.Studio.PolicyAdmin.Models;
using Xunit;

namespace Designer.Tests.Helpers;

public class PolicyRuleEditorTests
{
    private const string XacmlNamespace = "urn:oasis:names:tc:xacml:3.0:core:schema:wd-17";

    [Fact]
    public void AddRule_ToPolicyWithoutRules_AddsItAfterTheTargetAndBeforeTheObligations()
    {
        var policy = new XmlDocument { PreserveWhitespace = true };
        policy.LoadXml(
            """
            <xacml:Policy xmlns:xacml="urn:oasis:names:tc:xacml:3.0:core:schema:wd-17" PolicyId="p" Version="1.0" RuleCombiningAlgId="urn:oasis:names:tc:xacml:3.0:rule-combining-algorithm:deny-overrides">
              <xacml:Target/>
              <xacml:ObligationExpressions/>
            </xacml:Policy>
            """
        );

        bool added = PolicyRuleEditor.AddRule(
            policy,
            new PolicyRule
            {
                RuleId = "rule-1",
                Subject = ["urn:altinn:org:[org]"],
                Actions = ["signature-access"],
                Resources =
                [
                    ["urn:altinn:org:ttd", "urn:altinn:app:my-app"],
                ],
            }
        );

        Assert.True(added);
        string[] children = policy.DocumentElement.ChildNodes.OfType<XmlElement>().Select(e => e.LocalName).ToArray();
        Assert.Equal(["Target", "Rule", "ObligationExpressions"], children);
        XmlElement rule = Assert.IsType<XmlElement>(policy.GetElementsByTagName("Rule", XacmlNamespace)[0]);
        Assert.Equal("rule-1", rule.GetAttribute("RuleId"));
        Assert.Equal("Permit", rule.GetAttribute("Effect"));
    }

    [Fact]
    public void RemovePermitRule_RemovesOnlyThePermitRuleWithThatId()
    {
        const string policyXml = """
            <xacml:Policy xmlns:xacml="urn:oasis:names:tc:xacml:3.0:core:schema:wd-17" PolicyId="p" Version="1.0" RuleCombiningAlgId="urn:oasis:names:tc:xacml:3.0:rule-combining-algorithm:deny-overrides">
              <xacml:Target />
              <xacml:Rule RuleId="rule-1" Effect="Permit" />
              <xacml:Rule RuleId="rule-1" Effect="Deny" />
              <xacml:Rule RuleId="rule-2" Effect="Permit" />
            </xacml:Policy>
            """;
        var policy = new XmlDocument { PreserveWhitespace = true };
        policy.LoadXml(policyXml);

        bool removed = PolicyRuleEditor.RemovePermitRule(policy, "rule-1");

        Assert.True(removed);
        Assert.Equal(policyXml.Replace("\n  <xacml:Rule RuleId=\"rule-1\" Effect=\"Permit\" />", ""), policy.OuterXml);
    }
}
