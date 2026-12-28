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

    /// <summary>
    /// Makes a rule of when components are hidden no longer hide or show a component: removes each of its
    /// <c>selectedFields</c> that names the component, in a row of a repeating group or not. The others stay.
    /// </summary>
    public void RemoveComponent(RuleEntry rule, string id)
    {
        SerializationCompat.ThrowIfNull(rule, nameof(rule));
        SerializationCompat.ThrowIfNull(id, nameof(id));
        if (!ReferenceEquals(rule.Document, _edit.Document))
        {
            throw new ArgumentException("The rule is not from the document being changed.", nameof(rule));
        }

        if (
            rule.Node.Type != NanoJsonType.Object
            || AppFileJson.Find(
                rule.Node,
                V8RuleConfigurationParser.SelectedFieldsName,
                out NanoJsonProperty fields,
                exactCase: true
            ) != 1
            || fields.Value.Type != NanoJsonType.Object
        )
        {
            return;
        }

        foreach (NanoJsonProperty field in fields.Value.EnumerateObject())
        {
            if (
                field.Value.TryGetString(out string named)
                && V8RuleConfigurationParser.WithoutRowPlaceholders(named) == id
            )
            {
                _edit.Json.Remove(fields.Value, field);
            }
        }
    }
}
