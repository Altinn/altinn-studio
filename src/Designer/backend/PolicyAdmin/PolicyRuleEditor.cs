using System.Xml;
using Altinn.Authorization.ABAC.Utils;
using Altinn.Studio.PolicyAdmin.Models;

namespace Altinn.Studio.PolicyAdmin;

/// <summary>
/// Adds and removes single rules in a policy document without parsing the rest of it. <see cref="PolicyConverter"/>
/// writes every rule as Permit and drops conditions, and the XACML serializer cannot write conditions, so a round trip
/// through either would change the rules that are already there.
/// </summary>
public static class PolicyRuleEditor
{
    private const string XacmlNamespace = "urn:oasis:names:tc:xacml:3.0:core:schema:wd-17";

    private const string RuleIdSegment = ":ruleid:";

    /// <summary>
    /// Adds the rule after the policy's last rule, unless the policy has a rule with the same id.
    /// </summary>
    /// <returns>Whether the rule was added.</returns>
    public static bool AddRule(XmlDocument policyDocument, PolicyRule rule)
    {
        XmlElement policyElement = GetPolicyElement(policyDocument);
        List<XmlElement> children = policyElement.ChildNodes.OfType<XmlElement>().ToList();
        List<XmlElement> rules = children.Where(child => IsXacml(child, "Rule")).ToList();
        if (rules.Exists(existingRule => IsSameRuleId(existingRule.GetAttribute("RuleId"), rule.RuleId)))
        {
            return false;
        }

        XmlNode newRule = policyDocument.ImportNode(SerializeRule(rule), deep: true);
        XmlElement? anchor = rules.LastOrDefault() ?? children.FirstOrDefault(child => IsXacml(child, "Target"));
        XmlNode indentation = policyDocument.CreateWhitespace("\n  ");
        if (anchor is null)
        {
            policyElement.PrependChild(newRule);
            policyElement.PrependChild(indentation);
        }
        else
        {
            policyElement.InsertAfter(newRule, anchor);
            policyElement.InsertAfter(indentation, anchor);
        }

        return true;
    }

    /// <summary>
    /// Removes the Permit rules that have the given id. A rule whose id only ends in the same <c>:ruleid:</c> segment is
    /// removed only when that segment is a task the rule names. Deny rules stay, since removing one would grant more.
    /// </summary>
    /// <returns>Whether a rule was removed.</returns>
    public static bool RemovePermitRule(XmlDocument policyDocument, string ruleId)
    {
        XmlElement policyElement = GetPolicyElement(policyDocument);
        List<XmlElement> rulesToRemove = policyElement
            .ChildNodes.OfType<XmlElement>()
            .Where(child =>
                IsXacml(child, "Rule") && IsRuleToRemove(child, ruleId) && child.GetAttribute("Effect") == "Permit"
            )
            .ToList();

        foreach (XmlElement rule in rulesToRemove)
        {
            if (rule.PreviousSibling is XmlWhitespace or XmlSignificantWhitespace)
            {
                policyElement.RemoveChild(rule.PreviousSibling);
            }

            policyElement.RemoveChild(rule);
        }

        return rulesToRemove.Count > 0;
    }

    /// <summary>
    /// Whether two rule ids name the same rule. Saving in Designer's policy editor replaces everything before the
    /// <c>:ruleid:</c> segment, so ids that end in the same segment are the same rule.
    /// </summary>
    public static bool IsSameRuleId(string existingRuleId, string? ruleId)
    {
        if (ruleId is null || existingRuleId == ruleId)
        {
            return ruleId is not null;
        }

        int segmentStart = ruleId.LastIndexOf(RuleIdSegment, StringComparison.Ordinal);
        return segmentStart >= 0 && existingRuleId.EndsWith(ruleId[segmentStart..], StringComparison.Ordinal);
    }

    private static bool IsRuleToRemove(XmlElement rule, string ruleId)
    {
        string existingRuleId = rule.GetAttribute("RuleId");
        if (existingRuleId == ruleId)
        {
            return true;
        }

        if (!IsSameRuleId(existingRuleId, ruleId))
        {
            return false;
        }

        string taskId = ruleId[(ruleId.LastIndexOf(RuleIdSegment, StringComparison.Ordinal) + RuleIdSegment.Length)..];
        return rule.GetElementsByTagName("Match", XacmlNamespace)
            .OfType<XmlElement>()
            .Any(match =>
                match
                    .GetElementsByTagName("AttributeDesignator", XacmlNamespace)
                    .OfType<XmlElement>()
                    .FirstOrDefault()
                    ?.GetAttribute("AttributeId") == "urn:altinn:task"
                && match
                    .GetElementsByTagName("AttributeValue", XacmlNamespace)
                    .OfType<XmlElement>()
                    .FirstOrDefault()
                    ?.InnerText == taskId
            );
    }

    private static XmlElement GetPolicyElement(XmlDocument policyDocument) =>
        policyDocument.DocumentElement ?? throw new XmlException("The policy document has no root element.");

    private static XmlElement SerializeRule(PolicyRule rule)
    {
        var policyWithRule = PolicyConverter.ConvertPolicy(new ResourcePolicy { Rules = [rule] });
        var serialized = new XmlDocument { PreserveWhitespace = true };
        using (var stream = new MemoryStream())
        {
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true }))
            {
                XacmlSerializer.WritePolicy(writer, policyWithRule);
            }

            stream.Position = 0;
            serialized.Load(stream);
        }

        return serialized.GetElementsByTagName("Rule", XacmlNamespace).OfType<XmlElement>().Single();
    }

    private static bool IsXacml(XmlElement element, string localName) =>
        element.LocalName == localName && element.NamespaceURI == XacmlNamespace;
}
