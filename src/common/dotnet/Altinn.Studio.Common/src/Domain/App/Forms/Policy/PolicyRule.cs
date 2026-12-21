using System;
using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Whether a rule permits or denies what it applies to.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum PolicyEffect
{
    /// <summary>The rule permits a request it applies to.</summary>
    Permit,

    /// <summary>The rule denies a request it applies to.</summary>
    Deny,
}

/// <summary>
/// A rule of an authorization policy as Altinn authorization reads it: valid, as <see cref="FormsPolicyParser"/> gave
/// it.
/// </summary>
/// <remarks>
/// Altinn authorization does not read the target of a rule as XACML nests it. It asks of each category on its own,
/// subject, resource and action, whether one <c>AllOf</c> of the target has matches of that category and all of them
/// hold, wherever the <c>AllOf</c> is. A rule applies to a request when that holds for all three, and a category the
/// target has no match of holds for any request. So a rule is who it is for, which resources it covers and which
/// actions it grants, each as alternatives.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record PolicyRule
{
    internal PolicyRule(string id, PolicyEffect effect, ValueList<PolicyAnyOf> target, bool hasCondition)
    {
        Id = id;
        Effect = effect;
        Target = target;
        Subjects = Alternatives(PolicyAttributes.SubjectCategory);
        Resources = Alternatives(PolicyAttributes.ResourceCategory);
        Actions = Alternatives(PolicyAttributes.ActionCategory);
        HasCondition = hasCondition;
    }

    internal ValueList<PolicyAnyOf> Target { get; }

    private ValueList<PolicyAllOf> Alternatives(string category) =>
        [.. Target.SelectMany(group => group.InCategory(category))];

    /// <summary>The <c>RuleId</c>, which is never empty.</summary>
    public string Id { get; }

    /// <summary>Whether the rule permits or denies.</summary>
    public PolicyEffect Effect { get; }

    /// <summary>Who the rule is for: anyone that one of these holds for. Empty when it is for anyone.</summary>
    public ValueList<PolicyAllOf> Subjects { get; }

    /// <summary>The subject alternatives grouped as written, for a target that must also match under XACML.</summary>
    public ValueList<ValueList<PolicyAllOf>> SubjectGroups =>
        [.. Target.Select(group => group.InCategory(PolicyAttributes.SubjectCategory)).Where(group => group.Count > 0)];

    /// <summary>The resources the rule covers: those one of these holds for. Empty when it covers every resource.</summary>
    public ValueList<PolicyAllOf> Resources { get; }

    /// <summary>The actions the rule grants: those one of these holds for. Empty when it grants every action.</summary>
    public ValueList<PolicyAllOf> Actions { get; }

    /// <summary>
    /// Whether the rule has a <c>Condition</c>, which can keep it from applying to a request its target applies to.
    /// </summary>
    public bool HasCondition { get; }

    /// <summary>Whether the rule is for a subject with these attributes, or <c>null</c> when that cannot be told.</summary>
    public bool? IsFor(IReadOnlyDictionary<string, string> subject) => PolicyAllOf.AnyHolds(Subjects, subject);

    /// <summary>Whether the rule covers a resource with these attributes, or <c>null</c> when that cannot be told.</summary>
    public bool? Covers(IReadOnlyDictionary<string, string> resource) => PolicyAllOf.AnyHolds(Resources, resource);

    /// <summary>Whether the rule grants an action, or <c>null</c> when that cannot be told.</summary>
    public bool? Grants(string action)
    {
        SerializationCompat.ThrowIfNull(action, nameof(action));
        return PolicyAllOf.AnyHolds(
            Actions,
            new Dictionary<string, string>(StringComparer.Ordinal) { [PolicyAttributes.ActionId] = action }
        );
    }
}

/// <summary>
/// The matches of one category in one <c>AllOf</c> of the target of a rule. It holds for a request when every one of
/// them does.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record PolicyAllOf
{
    internal PolicyAllOf(ValueList<PolicyMatch> matches)
    {
        Matches = matches;
    }

    /// <summary>The matches, in the order they are written. Never empty.</summary>
    public ValueList<PolicyMatch> Matches { get; }

    /// <summary>The matches given, to be written in a new rule.</summary>
    /// <exception cref="ArgumentException">No match is given.</exception>
    public static PolicyAllOf Of(params PolicyMatch[] matches)
    {
        SerializationCompat.ThrowIfNull(matches, nameof(matches));
        if (matches.Length == 0)
        {
            throw new ArgumentException("An AllOf has at least one match.", nameof(matches));
        }

        return new PolicyAllOf(ValueList.Create<PolicyMatch>(matches));
    }

    /// <summary>The first match of an attribute, or <c>null</c> when there is none.</summary>
    public PolicyMatch? Find(string attributeId)
    {
        foreach (PolicyMatch match in Matches)
        {
            if (match.AttributeId == attributeId)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether every match holds for a request with these attributes of the category, or <c>null</c> when that cannot
    /// be told.
    /// </summary>
    public bool? Holds(IReadOnlyDictionary<string, string> attributes)
    {
        SerializationCompat.ThrowIfNull(attributes, nameof(attributes));
        bool? result = true;
        foreach (PolicyMatch match in Matches)
        {
            switch (match.Accepts(attributes.TryGetValue(match.AttributeId, out string? value) ? value : null))
            {
                case false:
                    return false;
                case null:
                    result = null;
                    break;
            }
        }

        return result;
    }

    // Whether one of the alternatives holds, where none at all holds for any request.
    internal static bool? AnyHolds(ValueList<PolicyAllOf> alternatives, IReadOnlyDictionary<string, string> attributes)
    {
        SerializationCompat.ThrowIfNull(attributes, nameof(attributes));
        if (alternatives.Count == 0)
        {
            return true;
        }

        bool? result = false;
        foreach (PolicyAllOf alternative in alternatives)
        {
            switch (alternative.Holds(attributes))
            {
                case true:
                    return true;
                case null:
                    result = null;
                    break;
            }
        }

        return result;
    }
}

/// <summary>A <c>Match</c> in the target of a rule: a function that compares a value with an attribute of a request.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record PolicyMatch
{
    /// <summary>The function that compares strings exactly.</summary>
    public const string StringEqual = "urn:oasis:names:tc:xacml:1.0:function:string-equal";

    /// <summary>The function that compares strings and ignores case.</summary>
    public const string StringEqualIgnoreCase = "urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case";

    // Altinn authorization compares these as strings that are the same.
    internal const string StringIsIn = "urn:oasis:names:tc:xacml:1.0:function:string-is-in";

    internal PolicyMatch(string attributeId, string value, string function, string dataType, bool mustBePresent)
    {
        AttributeId = attributeId;
        Value = value;
        Function = function;
        DataType = dataType;
        MustBePresent = mustBePresent;
    }

    /// <summary>The attribute of the request it compares with.</summary>
    public string AttributeId { get; }

    /// <summary>The value, as it is written.</summary>
    public string Value { get; }

    /// <summary>The <c>MatchId</c>: one of the functions Altinn authorization knows.</summary>
    public string Function { get; }

    /// <summary>The data type of the value.</summary>
    public string DataType { get; }

    /// <summary>
    /// Whether a request without the attribute cannot be decided. Altinn authorization then decides nothing for the
    /// request.
    /// </summary>
    public bool MustBePresent { get; }

    /// <summary>A string the attribute must be exactly, to be written in a new rule.</summary>
    public static PolicyMatch Equal(string attributeId, string value) =>
        new(attributeId, value, StringEqual, PolicyAttributes.StringDataType, mustBePresent: false);

    /// <summary>A string the attribute must be, ignoring case, to be written in a new rule.</summary>
    public static PolicyMatch EqualIgnoringCase(string attributeId, string value) =>
        new(attributeId, value, StringEqualIgnoreCase, PolicyAttributes.StringDataType, mustBePresent: false);

    /// <summary>
    /// Whether it holds for the value a request has for the attribute, given as <c>null</c> when the request has none,
    /// or <c>null</c> when that cannot be told. It does not hold for a request without the attribute, which cannot be
    /// told when the attribute must be present. It cannot be told for a function that does more than compare strings.
    /// </summary>
    public bool? Accepts(string? value)
    {
        if (value is null)
        {
            return MustBePresent ? null : false;
        }

        // The values of a request for an app are strings, and a value of another type is never the same.
        if (DataType != PolicyAttributes.StringDataType)
        {
            return false;
        }

        return Function switch
        {
            StringEqual or StringIsIn => string.Equals(Value, value, StringComparison.Ordinal),
            StringEqualIgnoreCase => string.Equals(Value, value, StringComparison.OrdinalIgnoreCase),
            _ => null,
        };
    }

    /// <summary>Whether this match guarantees another match on the same attribute.</summary>
    public bool Implies(PolicyMatch other)
    {
        SerializationCompat.ThrowIfNull(other, nameof(other));
        if (AttributeId != other.AttributeId || DataType != other.DataType)
            return false;
        if (Function == other.Function && Value == other.Value)
            return true;
        // An exact match can imply a case-insensitive one, but the converse does not hold.
        return DataType == PolicyAttributes.StringDataType
            && Function switch
            {
                StringEqual or StringIsIn => other.Accepts(Value) == true,
                StringEqualIgnoreCase => other.Function == StringEqualIgnoreCase && other.Accepts(Value) == true,
                _ => false,
            };
    }
}

internal sealed record PolicyAnyOf(ValueList<PolicyAlternative> Alternatives)
{
    internal ValueList<PolicyAllOf> InCategory(string category)
    {
        var alternatives = new List<PolicyAllOf>();
        foreach (var alternative in Alternatives)
        {
            ValueList<PolicyMatch> matches =
            [
                .. alternative.Matches.Where(m => m.Category == category).Select(m => m.Match),
            ];
            if (matches.Count > 0)
            {
                alternatives.Add(new PolicyAllOf(matches));
            }
        }
        return [.. alternatives];
    }
}

internal sealed record PolicyAlternative(ValueList<(string Category, PolicyMatch Match)> Matches);
