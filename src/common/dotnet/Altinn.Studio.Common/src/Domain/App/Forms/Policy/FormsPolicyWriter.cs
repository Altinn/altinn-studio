using System;
using System.Globalization;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes what Altinn authorization reads in a policy file, into an <see cref="AppFileEdit"/>. Everything it does not
/// change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsPolicyWriter
{
    private const string RuleIdPrefix = "urn:altinn:example:ruleid";
    private const string XacmlPrefix = "xacml";

    private readonly AppFileEdit _edit;
    private readonly FormsPolicyDocument _document;
    private string? _prefix;
    private int _next;

    /// <summary>A writer into the changes of one document. Two writers into the same changes give rules the same id.</summary>
    public FormsPolicyWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
        _document =
            edit.Document as FormsPolicyDocument
            ?? throw new ArgumentException("The changes are not to a policy file.", nameof(edit));
    }

    /// <summary>
    /// Adds a rule after the ones the policy has, and gives the id it is written with: the next number after those of
    /// the rules numbered as Altinn Studio numbers them.
    /// </summary>
    /// <param name="effect">Whether the rule permits or denies.</param>
    /// <param name="description">What the rule is for, for a person who reads the policy.</param>
    /// <param name="subjectGroups">One group per subject AnyOf. None for anyone.</param>
    /// <param name="resources">What the rule covers. None for every resource.</param>
    /// <param name="actions">What the rule grants. None for every action.</param>
    public string AddRule(
        PolicyEffect effect,
        string description,
        ValueList<ValueList<PolicyAllOf>> subjectGroups,
        ValueList<PolicyAllOf> resources,
        ValueList<PolicyAllOf> actions
    )
    {
        SerializationCompat.ThrowIfNull(description, nameof(description));
        if (_prefix is null)
        {
            (_prefix, _next) = NextRuleId();
        }

        string id = _prefix + ":" + (_next++).ToString(CultureInfo.InvariantCulture);
        var target = new XmlNewElement(FormsPolicyDocument.XacmlNamespace, "Target", XacmlPrefix);
        foreach (var subjects in subjectGroups)
        {
            AddAnyOf(target, subjects, PolicyAttributes.SubjectCategory);
        }

        AddAnyOf(target, resources, PolicyAttributes.ResourceCategory);
        AddAnyOf(target, actions, PolicyAttributes.ActionCategory);
        XmlNewElement rule = Element(FormsPolicyDocument.RuleName)
            .With("RuleId", id)
            .With("Effect", effect == PolicyEffect.Permit ? "Permit" : "Deny")
            .With(Element("Description", description))
            .With(target);

        // The obligations and advice of a policy come after its rules.
        XmlSourceElement root = _document.Root;
        XmlSourceElement? after =
            root.Child(FormsPolicyDocument.XacmlNamespace, "ObligationExpressions")
            ?? root.Child(FormsPolicyDocument.XacmlNamespace, "AdviceExpressions");
        if (after is not null)
        {
            _edit.Xml.InsertBefore(after, rule);
        }
        else
        {
            _edit.Xml.Append(root, rule);
        }

        return id;
    }

    private static void AddAnyOf(XmlNewElement target, ValueList<PolicyAllOf> alternatives, string category)
    {
        if (alternatives.Count == 0)
        {
            return;
        }

        XmlNewElement anyOf = Element("AnyOf");
        foreach (PolicyAllOf alternative in alternatives)
        {
            XmlNewElement allOf = Element("AllOf");
            foreach (PolicyMatch match in alternative.Matches)
            {
                allOf.With(
                    Element("Match")
                        .With("MatchId", match.Function)
                        .With(Element("AttributeValue", match.Value).With("DataType", match.DataType))
                        .With(
                            Element("AttributeDesignator")
                                .With("AttributeId", match.AttributeId)
                                .With("Category", category)
                                .With("DataType", match.DataType)
                                .With("MustBePresent", match.MustBePresent ? "true" : "false")
                        )
                );
            }

            anyOf.With(allOf);
        }

        target.With(anyOf);
    }

    private static XmlNewElement Element(string name, string? text = null) =>
        new(FormsPolicyDocument.XacmlNamespace, name, XacmlPrefix, text);

    // Studio numbers rules as urn:altinn:example:ruleid:1, 2 and on. The prefix is that of the highest number.
    private (string Prefix, int Next) NextRuleId()
    {
        string prefix = RuleIdPrefix;
        int highest = 0;
        foreach (PolicyRuleEntry rule in _document.Rules)
        {
            string? id = rule.Node.Attribute(string.Empty, "RuleId")?.Value;
            int colon = id?.LastIndexOf(':', StringComparison.Ordinal) ?? -1;
            if (id is null || colon < 0 || !id.Substring(0, colon).EndsWith("ruleid", StringComparison.Ordinal))
            {
                continue;
            }

            string digits = id.Substring(colon + 1);
            if (
                int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && number > highest
            )
            {
                highest = number;
                prefix = id.Substring(0, colon);
            }
        }

        return (prefix, highest + 1);
    }
}
