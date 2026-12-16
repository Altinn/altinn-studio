using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Parses the rules of a <see cref="FormsRuleConfigurationDocument"/> as the app frontend of a v8 app reads them. A
/// rule either parses into a valid value or gives an <see cref="AppFileProblem"/>, and one that does not parse does
/// not keep the others from being parsed.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class V8RuleConfigurationParser
{
    internal const string SelectedFunctionName = "selectedFunction";
    internal const string InputParamsName = "inputParams";
    internal const string OutParamsName = "outParams";
    internal const string SelectedActionName = "selectedAction";
    internal const string SelectedFieldsName = "selectedFields";

    // The action that shows the components when the function says true. Any other hides them.
    private const string ShowAction = "Show";

    // What a repeating group's row is written as in the id of a component, which the app frontend replaces with the
    // number of the row.
    private static readonly string[] _rowPlaceholders = ["[{0}]", "[{1}]", "{0}", "{1}"];

    private readonly FormsRuleConfigurationDocument _document;

    /// <summary>A parser of the rules of a document.</summary>
    public V8RuleConfigurationParser(FormsRuleConfigurationDocument document)
    {
        SerializationCompat.ThrowIfNull(document, nameof(document));
        _document = document;
    }

    /// <summary>Parses one rule of when components are hidden, or says what is wrong with it and where.</summary>
    public bool TryParse(
        RuleEntry rule,
        [NotNullWhen(true)] out V8ConditionalRendering? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(rule, nameof(rule));
        if (!ReferenceEquals(rule.Document, _document))
        {
            throw new ArgumentException("The rule is not from the document this parser reads.", nameof(rule));
        }

        value = null;
        if (AppFileJson.Find(rule.Rules, rule.Id, out _, exactCase: true) > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, rule.Path, rule.Range);
            return false;
        }

        if (rule.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, rule.Path, rule.Range);
            return false;
        }

        if (
            !TryReadText(rule, SelectedFunctionName, out string? function, out problem)
            || !TryReadText(rule, SelectedActionName, out string? action, out problem)
            || !TryReadTexts(rule, InputParamsName, out var inputs, out problem)
            || !TryReadTexts(rule, SelectedFieldsName, out var fields, out problem)
        )
        {
            return false;
        }

        if (function is null || function.Length == 0)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Missing,
                rule.Path + "/" + SelectedFunctionName,
                rule.Range
            );
            return false;
        }

        var inputList = new List<V8RuleInput>(inputs.Count);
        foreach (var (name, field) in inputs)
        {
            inputList.Add(new V8RuleInput(name, field));
        }

        var components = new List<string>(fields.Count);
        foreach (var (_, field) in fields)
        {
            string id = WithoutRowPlaceholders(field);
            if (!components.Contains(id))
            {
                components.Add(id);
            }
        }

        value = new V8ConditionalRendering(
            rule.Id,
            function,
            [.. inputList],
            string.Equals(action, ShowAction, StringComparison.OrdinalIgnoreCase),
            [.. components]
        );
        return true;
    }

    /// <summary>
    /// Parses one data processing rule (<c>ruleConnection</c>), or says what is wrong with it and where.
    /// </summary>
    public bool TryParse(
        RuleEntry rule,
        [NotNullWhen(true)] out V8DataProcessingRule? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        SerializationCompat.ThrowIfNull(rule, nameof(rule));
        if (!ReferenceEquals(rule.Document, _document))
        {
            throw new ArgumentException("The rule is not from the document this parser reads.", nameof(rule));
        }

        value = null;
        if (AppFileJson.Find(rule.Rules, rule.Id, out _, exactCase: true) > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, rule.Path, rule.Range);
            return false;
        }

        if (rule.Node.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, rule.Path, rule.Range);
            return false;
        }

        if (
            !TryReadText(rule, SelectedFunctionName, out string? function, out problem)
            || !TryReadTexts(rule, InputParamsName, out var inputs, out problem)
            || !TryReadTexts(rule, OutParamsName, out var outputs, out problem)
        )
        {
            return false;
        }

        if (function is null || function.Length == 0)
        {
            problem = new AppFileProblem(
                AppFileProblemKind.Missing,
                rule.Path + "/" + SelectedFunctionName,
                rule.Range
            );
            return false;
        }

        var inputList = new List<V8RuleInput>(inputs.Count);
        foreach (var (name, field) in inputs)
        {
            inputList.Add(new V8RuleInput(name, field));
        }

        var outputList = new List<V8RuleOutput>(outputs.Count);
        foreach (var (name, field) in outputs)
        {
            outputList.Add(new V8RuleOutput(name, field));
        }

        value = new V8DataProcessingRule(rule.Id, function, [.. inputList], [.. outputList]);
        return true;
    }

    // The id of the component a field of selectedFields names, without the row of a repeating group.
    internal static string WithoutRowPlaceholders(string id)
    {
        var without = new System.Text.StringBuilder(id);
        foreach (string placeholder in _rowPlaceholders)
        {
            without.Replace(placeholder, string.Empty);
        }

        return without.ToString();
    }

    // The text a rule has under a name. Null when it has none there.
    private bool TryReadText(
        RuleEntry rule,
        string name,
        out string? text,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        if (
            !AppFileJson.TryReadString(
                rule.Node,
                name,
                out text,
                out AppFileProblemKind wrong,
                out NanoJsonValue at,
                exactCase: true
            )
        )
        {
            problem = new AppFileProblem(wrong, rule.Path + "/" + name, _document.Range(at));
            return false;
        }

        problem = null;
        return true;
    }

    // The texts of an object a rule has under a name, by their names, in the order they are written. Studio writes an
    // empty text where there are none.
    private bool TryReadTexts(
        RuleEntry rule,
        string name,
        out List<(string Name, string Text)> texts,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        texts = [];
        problem = null;
        string path = rule.Path + "/" + name;
        int count = AppFileJson.Find(rule.Node, name, out NanoJsonProperty written, exactCase: true);
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, _document.Range(written.Value));
            return false;
        }

        NanoJsonValue value = written.Value;
        if (count == 0 || value.Type == NanoJsonType.Null || value.TryGetString(out string empty) && empty.Length == 0)
        {
            return true;
        }

        if (value.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, _document.Range(value));
            return false;
        }

        foreach (NanoJsonProperty each in value.EnumerateObject())
        {
            string at = path + "/" + each.Name;
            if (texts.Exists(text => text.Name == each.Name))
            {
                problem = new AppFileProblem(AppFileProblemKind.Repeated, at, _document.Range(each.Value));
                return false;
            }

            if (!each.Value.TryGetString(out string text))
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, at, _document.Range(each.Value));
                return false;
            }

            texts.Add((each.Name, text));
        }

        return true;
    }
}

/// <summary>
/// A rule of when components are hidden, as the app frontend of a v8 app reads it: valid, as
/// <see cref="V8RuleConfigurationParser"/> gave it. The app frontend calls a function of the conditional rules of
/// <c>RuleHandler.js</c> with the values of fields of the data model, and hides or shows the components by what it
/// returns.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8ConditionalRendering
{
    internal V8ConditionalRendering(
        string id,
        string function,
        ValueList<V8RuleInput> inputs,
        bool shows,
        ValueList<string> components
    )
    {
        Id = id;
        Function = function;
        Inputs = inputs;
        Shows = shows;
        Components = components;
    }

    /// <summary>The id the rule is written under.</summary>
    public string Id { get; }

    /// <summary>The name of the function, which is never empty.</summary>
    public string Function { get; }

    /// <summary>What the function is called with: each field of the data model under the name it reads it by.</summary>
    public ValueList<V8RuleInput> Inputs { get; }

    /// <summary>
    /// Whether the components are shown when the function returns true, and hidden otherwise. When not, they are
    /// hidden when it returns true.
    /// </summary>
    public bool Shows { get; }

    /// <summary>
    /// The ids of the components it hides or shows, each once. A component in a repeating group is shown or hidden
    /// in each row, and its id is given without the row.
    /// </summary>
    public ValueList<string> Components { get; }
}

/// <summary>A field of the data model that a rule calls its function with, and the name the function reads it by.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8RuleInput
{
    internal V8RuleInput(string name, string field)
    {
        Name = name;
        Field = field;
    }

    /// <summary>The name the function reads the value by.</summary>
    public string Name { get; }

    /// <summary>
    /// The path of the field, as written. In a repeating group, the row is written as a placeholder, such as
    /// <c>{0}</c>, which the app frontend replaces with the row of the component.
    /// </summary>
    public string Field { get; }
}

/// <summary>
/// A rule of what is written into the data model when a field changes (<c>ruleConnection</c>), as the app frontend of
/// a v8 app reads it: valid, as <see cref="V8RuleConfigurationParser"/> gave it.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8DataProcessingRule
{
    internal V8DataProcessingRule(
        string id,
        string function,
        ValueList<V8RuleInput> inputs,
        ValueList<V8RuleOutput> outputs
    )
    {
        Id = id;
        Function = function;
        Inputs = inputs;
        Outputs = outputs;
    }

    /// <summary>The id the rule is written under.</summary>
    public string Id { get; }

    /// <summary>The name of the function in <c>ruleHandlerObject</c>, which is never empty.</summary>
    public string Function { get; }

    /// <summary>What the function is called with: each field of the data model under the name it reads it by.</summary>
    public ValueList<V8RuleInput> Inputs { get; }

    /// <summary>Where the function's return value is written, under each output parameter name.</summary>
    public ValueList<V8RuleOutput> Outputs { get; }
}

/// <summary>A field of the data model that a data processing rule writes its result to.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8RuleOutput
{
    internal V8RuleOutput(string name, string field)
    {
        Name = name;
        Field = field;
    }

    /// <summary>The output parameter name, typically <c>outParam0</c>.</summary>
    public string Name { get; }

    /// <summary>The path of the field, as written.</summary>
    public string Field { get; }
}
