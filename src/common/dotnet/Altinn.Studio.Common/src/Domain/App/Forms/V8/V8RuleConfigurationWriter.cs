using System;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Changes the rules of a <see cref="FormsRuleConfigurationDocument"/>, which only the app frontend of a v8 app reads,
/// through an <see cref="AppFileEdit"/>. Everything it does not change stays as written.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8RuleConfigurationWriter
{
    private readonly AppFileEdit _edit;

    /// <summary>A writer into the changes of one document.</summary>
    public V8RuleConfigurationWriter(AppFileEdit edit)
    {
        SerializationCompat.ThrowIfNull(edit, nameof(edit));
        _edit = edit;
    }

    /// <summary>Removes a rule, of either kind. The rules around it stay.</summary>
    public void RemoveRule(RuleEntry rule)
    {
        SerializationCompat.ThrowIfNull(rule, nameof(rule));
        if (!ReferenceEquals(rule.Document, _edit.Document))
        {
            throw new ArgumentException("The rule is not from the document being changed.", nameof(rule));
        }

        _edit.Json.Remove(rule.Rules, rule.Property);
    }
}
