using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the rules of a <see cref="FormsPolicyDocument"/> as Altinn authorization reads them, which it does the same
/// way whatever version of the app library the app has. A rule either parses into a valid <see cref="PolicyRule"/> or
/// gives an <see cref="AppFileProblem"/>, and one that does not parse does not keep the others from being parsed.
/// Altinn authorization reads no rule of a policy that has one that does not parse.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsPolicyParser
{
    private const string Target = "Target";
    private const string Condition = "Condition";
    private const string AnyOf = "AnyOf";
    private const string AllOf = "AllOf";
    private const string Match = "Match";
    private const string AttributeValue = "AttributeValue";
    private const string AttributeDesignator = "AttributeDesignator";

    // The functions Altinn authorization can match with. It fails on a request that meets any other.
    private static readonly HashSet<string> _functions = new(StringComparer.Ordinal)
    {
        PolicyMatch.StringEqual,
        PolicyMatch.StringEqualIgnoreCase,
        "urn:oasis:names:tc:xacml:1.0:function:anyURI-equal",
        "urn:oasis:names:tc:xacml:1.0:function:integer-one-and-only",
        "urn:oasis:names:tc:xacml:1.0:function:integer-equal",
        "urn:oasis:names:tc:xacml:1.0:function:string-is-in",
        "urn:oasis:names:tc:xacml:1.0:function:time-equal",
        "urn:oasis:names:tc:xacml:1.0:function:date-equal",
        "urn:oasis:names:tc:xacml:1.0:function:dateTime-equal",
        "urn:oasis:names:tc:xacml:1.0:function:string-regexp-match",
    };

    private readonly FormsPolicyDocument _document;

    /// <summary>A parser of the rules of a document.</summary>
    public FormsPolicyParser(FormsPolicyDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one rule, or says what is wrong with it and where.</summary>
    public bool TryParse(
        PolicyRuleEntry rule,
        [NotNullWhen(true)] out PolicyRule? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(rule, nameof(rule));
        if (!ReferenceEquals(rule.Document, _document))
        {
            throw new ArgumentException("The rule is not from the document this parser reads.", nameof(rule));
        }

        value = null;
        string path = Path(rule);
        if (!TryRequire(rule.Node, path, "RuleId", out string? id, out problem))
        {
            return false;
        }

        if (!TryRequire(rule.Node, path, "Effect", out string? written, out problem))
        {
            return false;
        }

        PolicyEffect effect;
        switch (written.Trim().ToUpperInvariant())
        {
            case "PERMIT":
                effect = PolicyEffect.Permit;
                break;
            case "DENY":
                effect = PolicyEffect.Deny;
                break;
            default:
                problem = Problem(AppFileProblemKind.WrongType, path + "/@Effect", rule.Node);
                return false;
        }

        if (
            !TryOnlyOne(rule.Node, path, Target, out XmlSourceElement? target, out problem)
            || !TryOnlyOne(rule.Node, path, Condition, out XmlSourceElement? condition, out problem)
        )
        {
            return false;
        }

        var subjects = new List<PolicyAllOf>();
        var resources = new List<PolicyAllOf>();
        var actions = new List<PolicyAllOf>();
        if (
            target is not null
            && !TryParseTarget(target, path + "/" + Target, subjects, resources, actions, out problem)
        )
        {
            return false;
        }

        value = new PolicyRule(id, effect, [.. subjects], [.. resources], [.. actions], condition is not null);
        return true;
    }

    private bool TryParseTarget(
        XmlSourceElement target,
        string path,
        List<PolicyAllOf> subjects,
        List<PolicyAllOf> resources,
        List<PolicyAllOf> actions,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        int anyOfs = 0;
        foreach (XmlSourceElement anyOf in target.Children)
        {
            if (!anyOf.Is(FormsPolicyDocument.XacmlNamespace, AnyOf))
            {
                problem = Problem(AppFileProblemKind.WrongType, path + "/" + anyOf.LocalName, anyOf);
                return false;
            }

            string anyOfPath = path + "/" + AnyOf + "[" + ++anyOfs + "]";
            int allOfs = 0;
            foreach (XmlSourceElement allOf in anyOf.Children)
            {
                if (!allOf.Is(FormsPolicyDocument.XacmlNamespace, AllOf))
                {
                    problem = Problem(AppFileProblemKind.WrongType, anyOfPath + "/" + allOf.LocalName, allOf);
                    return false;
                }

                string allOfPath = anyOfPath + "/" + AllOf + "[" + ++allOfs + "]";
                var subject = new List<PolicyMatch>();
                var resource = new List<PolicyMatch>();
                var action = new List<PolicyMatch>();
                int matches = 0;
                foreach (XmlSourceElement match in allOf.Children)
                {
                    if (!match.Is(FormsPolicyDocument.XacmlNamespace, Match))
                    {
                        problem = Problem(AppFileProblemKind.WrongType, allOfPath + "/" + match.LocalName, match);
                        return false;
                    }

                    string matchPath = allOfPath + "/" + Match + "[" + ++matches + "]";
                    if (!TryParseMatch(match, matchPath, out PolicyMatch? parsed, out string? category, out problem))
                    {
                        return false;
                    }

                    // Altinn authorization asks nothing of a match of any other category.
                    List<PolicyMatch>? of = category switch
                    {
                        PolicyAttributes.SubjectCategory => subject,
                        PolicyAttributes.ResourceCategory => resource,
                        PolicyAttributes.ActionCategory => action,
                        _ => null,
                    };
                    of?.Add(parsed);
                }

                if (matches == 0)
                {
                    problem = Problem(AppFileProblemKind.Missing, allOfPath + "/" + Match, allOf);
                    return false;
                }

                Add(subjects, subject);
                Add(resources, resource);
                Add(actions, action);
            }

            if (allOfs == 0)
            {
                problem = Problem(AppFileProblemKind.Missing, anyOfPath + "/" + AllOf, anyOf);
                return false;
            }
        }

        problem = null;
        return true;

        static void Add(List<PolicyAllOf> alternatives, List<PolicyMatch> matches)
        {
            if (matches.Count > 0)
            {
                alternatives.Add(new PolicyAllOf([.. matches]));
            }
        }
    }

    private bool TryParseMatch(
        XmlSourceElement match,
        string path,
        [NotNullWhen(true)] out PolicyMatch? value,
        [NotNullWhen(true)] out string? category,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = null;
        category = null;
        if (!TryRequire(match, path, "MatchId", out string? function, out problem))
        {
            return false;
        }

        if (!_functions.Contains(function))
        {
            problem = Problem(AppFileProblemKind.WrongType, path + "/@MatchId", match);
            return false;
        }

        // The value comes first, and the attribute it is compared with right after it.
        XmlSourceElement? written = match.Children.Count > 0 ? match.Children[0] : null;
        XmlSourceElement? designator = match.Children.Count > 1 ? match.Children[1] : null;
        if (written is null || !written.Is(FormsPolicyDocument.XacmlNamespace, AttributeValue))
        {
            problem = Problem(AppFileProblemKind.Missing, path + "/" + AttributeValue, match);
            return false;
        }

        if (designator is null || !designator.Is(FormsPolicyDocument.XacmlNamespace, AttributeDesignator))
        {
            problem = Problem(AppFileProblemKind.Missing, path + "/" + AttributeDesignator, match);
            return false;
        }

        string designatorPath = path + "/" + AttributeDesignator;
        if (
            !TryRequire(written, path + "/" + AttributeValue, "DataType", out string? valueType, out problem)
            || !TryRequire(designator, designatorPath, "AttributeId", out string? attributeId, out problem)
            || !TryRequire(designator, designatorPath, "Category", out category, out problem)
            || !TryRequire(designator, designatorPath, "DataType", out _, out problem)
            || !TryRequire(designator, designatorPath, "MustBePresent", out string? mustBePresent, out problem)
        )
        {
            category = null;
            return false;
        }

        bool required;
        switch (mustBePresent.Trim())
        {
            case "true" or "1":
                required = true;
                break;
            case "false" or "0":
                required = false;
                break;
            default:
                category = null;
                problem = Problem(AppFileProblemKind.WrongType, designatorPath + "/@MustBePresent", designator);
                return false;
        }

        value = new PolicyMatch(attributeId, written.Text, function, valueType, required);
        return true;
    }

    // An attribute that must be written and not be empty.
    private bool TryRequire(
        XmlSourceElement element,
        string path,
        string name,
        [NotNullWhen(true)] out string? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = element.Attribute(string.Empty, name)?.Value;
        if (value is null || value.Length == 0)
        {
            value = null;
            problem = Problem(AppFileProblemKind.Missing, path + "/@" + name, element);
            return false;
        }

        problem = null;
        return true;
    }

    // An element that may be written once.
    private bool TryOnlyOne(
        XmlSourceElement parent,
        string path,
        string name,
        out XmlSourceElement? found,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        found = null;
        foreach (XmlSourceElement child in parent.Children)
        {
            if (!child.Is(FormsPolicyDocument.XacmlNamespace, name))
            {
                continue;
            }

            if (found is not null)
            {
                problem = Problem(AppFileProblemKind.Repeated, path + "/" + name, child);
                return false;
            }

            found = child;
        }

        problem = null;
        return true;
    }

    private AppFileProblem Problem(AppFileProblemKind kind, string path, XmlSourceElement at) =>
        new(kind, path, _document.Range(at));

    internal static string Path(PolicyRuleEntry rule) => "/Policy/Rule[" + (rule.Index + 1) + "]";
}
