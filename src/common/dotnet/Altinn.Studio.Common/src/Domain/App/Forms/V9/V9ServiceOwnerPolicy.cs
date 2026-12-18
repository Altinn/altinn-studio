using System;
using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The v9 build check evaluates the whole XACML target. Every AnyOf must hold, even when several of them
/// constrain the same category. A role or access package cannot match a service owner token.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class V9ServiceOwnerPolicy
{
    /// <summary>
    /// Whether the rule can permit the action on the app to someone other than the service owner. It can unless its
    /// target rules that out both as XACML reads it and as Altinn authorization does, one category at a time. Only a
    /// match that compares strings rules anything out: one that names the service owner as who asks, another org or
    /// app as what is asked for, or another action. So a rule with a condition can, and so can one for a task.
    /// </summary>
    /// <param name="rule">The rule.</param>
    /// <param name="orgs">Every way the policy can name the service owner, such as a placeholder and its code.</param>
    /// <param name="apps">Every way the policy can name the app.</param>
    /// <param name="action">The action.</param>
    public static bool CanGrantOthers(
        PolicyRule rule,
        IReadOnlyCollection<string> orgs,
        IReadOnlyCollection<string> apps,
        string action
    )
    {
        SerializationCompat.ThrowIfNull(rule, nameof(rule));
        SerializationCompat.ThrowIfNull(orgs, nameof(orgs));
        SerializationCompat.ThrowIfNull(apps, nameof(apps));
        SerializationCompat.ThrowIfNull(action, nameof(action));
        if (rule.Effect != PolicyEffect.Permit)
        {
            return false;
        }

        bool asXacml = rule.Target.All(group =>
            group.Alternatives.Any(alternative => alternative.Matches.All(m => CanHold(m.Category, m.Match)))
        );
        return asXacml
            || new[]
            {
                PolicyAttributes.SubjectCategory,
                PolicyAttributes.ResourceCategory,
                PolicyAttributes.ActionCategory,
            }.All(category =>
            {
                var alternatives = rule.Target.SelectMany(group => group.InCategory(category)).ToList();
                return alternatives.Count == 0
                    || alternatives.Any(alternative => alternative.Matches.All(match => CanHold(category, match)));
            });

        bool CanHold(string category, PolicyMatch match)
        {
            StringComparison? comparison = match.Function switch
            {
                PolicyMatch.StringEqual => StringComparison.Ordinal,
                PolicyMatch.StringEqualIgnoreCase => StringComparison.OrdinalIgnoreCase,
                _ => null,
            };
            bool Names(IEnumerable<string> names, StringComparison how) =>
                names.Any(name => string.Equals(match.Value, name, how));
            return (category, match.AttributeId) switch
            {
                (PolicyAttributes.SubjectCategory, PolicyAttributes.Org) => comparison is null
                    || !Names(orgs, StringComparison.OrdinalIgnoreCase),
                (PolicyAttributes.ResourceCategory, PolicyAttributes.Org) => comparison is not { } how
                    || Names(orgs, how),
                (PolicyAttributes.ResourceCategory, PolicyAttributes.App) => comparison is not { } how
                    || Names(apps, how),
                (PolicyAttributes.ActionCategory, PolicyAttributes.ActionId) => comparison is not { } how
                    || string.Equals(match.Value, action, how),
                _ => true,
            };
        }
    }

    /// <summary>Whether the rule definitely permits the action in every state where the service owner needs it.</summary>
    public static bool Grants(PolicyRule rule, string org, string app, string action, IReadOnlyList<string>? endEvents)
    {
        SerializationCompat.ThrowIfNull(rule, nameof(rule));
        return rule is { Effect: PolicyEffect.Permit, HasCondition: false }
            && rule.Target.All(group =>
                group.Alternatives.Any(alternative => alternative.Matches.All(m => Holds(m.Category, m.Match)))
            );

        bool Holds(string category, PolicyMatch match)
        {
            if (match.Function is not (PolicyMatch.StringEqual or PolicyMatch.StringEqualIgnoreCase))
                return false;

            bool Is(string value) =>
                string.Equals(
                    match.Value,
                    value,
                    match.Function == PolicyMatch.StringEqual
                        ? StringComparison.Ordinal
                        : StringComparison.OrdinalIgnoreCase
                );
            return (category, match.AttributeId) switch
            {
                (PolicyAttributes.SubjectCategory or PolicyAttributes.ResourceCategory, PolicyAttributes.Org) => Is(
                    org
                ),
                (PolicyAttributes.ResourceCategory, PolicyAttributes.App) => Is(app),
                (PolicyAttributes.ActionCategory, PolicyAttributes.ActionId) => Is(action),
                (PolicyAttributes.ResourceCategory, PolicyAttributes.EndEvent) => string.Equals(
                    action,
                    "complete",
                    StringComparison.OrdinalIgnoreCase
                )
                    && endEvents is not null
                    && endEvents.Any(Is),
                _ => false,
            };
        }
    }
}
