using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The rules of a layout set of a forms app as they are written, in <c>App/ui/{layoutSet}/RuleConfiguration.json</c>:
/// when a component is hidden (<c>conditionalRendering</c>), and what is written into the data model when a field
/// changes (<c>ruleConnection</c>), each by a function of <c>RuleHandler.js</c>. It knows where things are written and
/// nothing of what they mean: the parser of a version gives what that version reads, and the writer of a version
/// changes it through <see cref="Edit"/>.
/// </summary>
/// <remarks>
/// The app frontend reads the file, and it takes a name as it is written. Only v8 reads it: v9 has expressions in
/// their place.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsRuleConfigurationDocument : IAppDocument
{
    internal const string DataName = "data";
    internal const string ConditionalRenderingName = "conditionalRendering";
    internal const string RuleConnectionName = "ruleConnection";

    private readonly JsonObjectFile _file;

    private FormsRuleConfigurationDocument(JsonObjectFile file)
    {
        _file = file;
        var problems = new List<AppFileProblem>();
        NanoJsonValue data = Member(file.Root, DataName, "/" + DataName, problems);
        ConditionalRendering = Rules(data, ConditionalRenderingName, problems);
        DataProcessing = Rules(data, RuleConnectionName, problems);
        Problems = [.. problems];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content => _file.Content;

    /// <summary>
    /// The rules of when a component is hidden, each a place to read from and to write to, in the order they are
    /// written. Empty when the file has none, and when <see cref="Problems"/> says why they could not be found.
    /// </summary>
    public ValueList<RuleEntry> ConditionalRendering { get; }

    /// <summary>
    /// The rules of what is written into the data model when a field changes, each a place to read from and to write
    /// to, in the order they are written. Empty when the file has none, and when <see cref="Problems"/> says why they
    /// could not be found.
    /// </summary>
    public ValueList<RuleEntry> DataProcessing { get; }

    /// <summary>
    /// What kept the document from finding the rules: <c>data</c> or a set of rules written twice, or not written as
    /// an object.
    /// </summary>
    public ValueList<AppFileProblem> Problems { get; }

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsRuleConfigurationDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(utf8, out JsonObjectFile? file, out error)
            ? new FormsRuleConfigurationDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsRuleConfigurationDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        document = JsonObjectFile.TryRead(content, out JsonObjectFile? file, out error)
            ? new FormsRuleConfigurationDocument(file)
            : null;
        return document is not null;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content);

    // Where a value is written. A parser asks when it has a problem to report.
    internal TextRange Range(NanoJsonValue value) => _file.Range(value);

    private ValueList<RuleEntry> Rules(NanoJsonValue data, string name, List<AppFileProblem> problems)
    {
        string path = "/" + DataName + "/" + name;
        NanoJsonValue rules = Member(data, name, path, problems);
        if (rules.Type != NanoJsonType.Object)
        {
            return [];
        }

        var entries = new List<RuleEntry>();
        foreach (NanoJsonProperty rule in rules.EnumerateObject())
        {
            entries.Add(new RuleEntry(this, rules, rule, path, _file.Range(rule.Value)));
        }

        return [.. entries];
    }

    // What an object has under a name, when it is written once as an object. Otherwise nothing, and a problem unless
    // it is not written at all, or written as null.
    private NanoJsonValue Member(NanoJsonValue container, string name, string path, List<AppFileProblem> problems)
    {
        int count = AppFileJson.Find(container, name, out NanoJsonProperty member, exactCase: true);
        if (count == 1 && member.Value.Type == NanoJsonType.Object)
        {
            return member.Value;
        }

        if (count > 1)
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.Repeated, path, _file.Range(member.Value)));
        }
        else if (count == 1 && member.Value.Type != NanoJsonType.Null)
        {
            problems.Add(new AppFileProblem(AppFileProblemKind.WrongType, path, _file.Range(member.Value)));
        }

        return default;
    }
}

/// <summary>
/// One rule of a rule configuration, written under its id: a place to read from and to write to. What it says is for
/// the parser of a version to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class RuleEntry
{
    internal RuleEntry(
        FormsRuleConfigurationDocument document,
        NanoJsonValue rules,
        NanoJsonProperty rule,
        string rulesPath,
        TextRange range
    )
    {
        Document = document;
        Rules = rules;
        Property = rule;
        Id = rule.Name;
        Path = rulesPath + "/" + Escape(Id);
        Range = range;
    }

    /// <summary>The id the rule is written under.</summary>
    public string Id { get; }

    /// <summary>Where the rule is written.</summary>
    public TextRange Range { get; }

    internal FormsRuleConfigurationDocument Document { get; }

    // The object of the rules it is one of.
    internal NanoJsonValue Rules { get; }

    // The rule as it is written: its id and its value.
    internal NanoJsonProperty Property { get; }

    internal NanoJsonValue Node => Property.Value;

    // Where it is in the file, as a JSON pointer.
    internal string Path { get; }

    // A name in a JSON pointer has ~ written as ~0 and / as ~1.
    private static string Escape(string name)
    {
        var escaped = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            _ = c switch
            {
                '~' => escaped.Append("~0"),
                '/' => escaped.Append("~1"),
                _ => escaped.Append(c),
            };
        }

        return escaped.ToString();
    }
}
