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
