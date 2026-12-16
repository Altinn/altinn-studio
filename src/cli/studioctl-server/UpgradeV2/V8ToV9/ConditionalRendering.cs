using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Writes each rule of when components are hidden as an expression on the components, and removes the rule. v9 does
/// not read the rules. A v8 app hides or shows the components of a rule by what a function of its
/// <c>RuleHandler.js</c> returns for fields of the data model, and v9 by the expression each component has as
/// <c>hidden</c>.
/// </summary>
/// <remarks>
/// A function becomes an expression only when the expression gives the same answer for every value the fields can
/// have, which the types of the data model and the options of the components that fill in the fields tell. A rule
/// whose function is not converted stays in <c>RuleConfiguration.json</c>, and its components as they are, for a
/// person. When it is, every component of the rule that a page has gets the expression, and the rule keeps only the
/// components no page has, for a person. What is left in the file after the upgrade is what a person has to do.
/// </remarks>
internal sealed class ConditionalRendering : IMigration
{
    // The only components the options of which bound what a field can hold: a person can choose nothing else in them.
    private static readonly HashSet<string> _choosingTypes = new(StringComparer.Ordinal)
    {
        "RadioButtons",
        "Dropdown",
        "Checkboxes",
    };

    public string Id => "layouts.conditionalRendering";
    public string Name => "Conditional rendering rules";
    public string CleanMessage => "No layout set has rules of when components are hidden";

    public void Define(MigrationBuilder migration)
    {
        var configurations = migration.Edits(FormsAppFiles.RuleConfigurations);
        var pages = migration.Edits(FormsAppFiles.Layouts);
        var handlers = migration.Reads(FormsAppFiles.RuleHandlers);
        var optionFiles = migration.Reads(FormsAppFiles.Options);
        // What the fields can hold is what they could hold in v8, where the rules ran.
        var sourcePages = migration.ReadsSource(FormsAppFiles.Layouts);
        var layoutSets = migration.ReadsSource(FormsAppFiles.LayoutSets);
        var metadata = migration.ReadsSource(FormsAppFiles.Metadata);
        var models = migration.ReadsSource(V8Code.DataModels);
        migration.Runs(run =>
        {
            var files = run.Open(configurations);
            if (files.All(file => file.Document.ConditionalRendering.Count == 0))
                return;

            var app = new AppRules(
                run.Open(pages),
                run.Read(sourcePages),
                run.Read(handlers),
                run.Read(optionFiles),
                DataTypes(run.Read(layoutSets), run.Read(metadata)),
                DataModelFields.Compile(run.Read(models))
            );
            foreach (var file in files)
                Convert(run, file, app);
        });
    }

    private static void Convert(MigrationRun run, OpenFile<FormsRuleConfigurationDocument> file, AppRules app)
    {
        var parser = new V8RuleConfigurationParser(file.Document);
        var writer = new V8RuleConfigurationWriter(file.Edit);
        var rules = file
            .Document.ConditionalRendering.Select(entry =>
                parser.TryParse(entry, out V8ConditionalRendering? rule, out _) ? (Entry: entry, Rule: rule) : default
            )
            .Where(each => each.Rule is not null)
            .ToList();
        if (rules.Count == 0)
            return;

        var folder = file.Path.Parent ?? throw new InvalidOperationException("A rule configuration is in a folder.");
        var neededFields = rules
            .SelectMany(each => each.Rule?.Inputs ?? [])
            .Select(input => RulePaths.Field(input.Field))
            .ToHashSet(StringComparer.Ordinal);
        var set = app.LayoutSet(folder, neededFields);
        foreach (var (entry, rule) in rules)
        {
            var at = new Evidence(file.Path, entry.Range.Start.Line, rule.Id);
            if (Left(rule, set, file.Path) is { } left)
            {
                run.Report(Finding.Manual(left.Code, left.Message, [at]));
                continue;
            }

            var hidden = set.Hidden(rule);
            var evidence = new List<Evidence> { at };
            var found = rule.Components.Where(id => set.Component(id) is not null).ToList();
            foreach (var target in found.Select(set.Component))
            {
                if (target?.Hide(hidden) is { } changed)
                    evidence.Add(changed);
            }
            var all = found.Count == rule.Components.Count;
            if (all)
                writer.RemoveRule(entry);
            else
                found.ForEach(id => writer.RemoveComponent(entry, id));
            run.Report(
                Finding.Changed(
                    "layouts.conditionalConverted",
                    $"Wrote the rule '{rule.Id}' in {file.Path} as `hidden` on {Names(found)}, and removed "
                        + (all ? "the rule." : "them from the rule."),
                    [.. evidence]
                )
            );
            if (!all)
                run.Report(Finding.Manual("layouts.conditionalTargets", Missing(rule, set, file.Path), [at]));
        }
        set.Write();
    }

    // Why a rule is left to a person, or null when it is converted.
    private static (string Code, string Message)? Left(V8ConditionalRendering rule, LayoutSetRules set, AppPath path)
    {
        const string Todo = "Write when the components are hidden as `hidden` on them, and remove the rule.";
        var named = $"The rule '{rule.Id}' in {path}";
        if (rule.Components.Count == 0)
            return ("layouts.conditionalEmpty", $"{named} hides or shows no component. Remove it.");
        if (set.Handler is not { } handler)
            return (
                "layouts.conditionalHandler",
                $"{named} calls '{rule.Function}', and the layout set has no RuleHandler.js. {Todo}"
            );
        if (handler.Read is null)
            return (
                "layouts.conditionalHandler",
                $"{named} calls '{rule.Function}' in {handler.Path}, which cannot be read as JavaScript: "
                    + $"{handler.Error}. {Todo}"
            );

        if (rule.Components.All(id => set.Component(id) is null))
            return ("layouts.conditionalTargets", Missing(rule, set, path));

        if (set.Conversion(rule).Failure is { } failure)
            return (
                "layouts.conditionalFailed",
                $"{named} calls '{rule.Function}', which the upgrade cannot write as an expression: "
                    + $"{failure.Message}. {Todo}"
            );
        return null;
    }

    private static string Missing(V8ConditionalRendering rule, LayoutSetRules set, AppPath path) =>
        $"The rule '{rule.Id}' in {path} hides or shows "
        + Names(rule.Components.Where(id => set.Component(id) is null))
        + ", which no page of the layout set has that can be read. Write when the components are hidden as `hidden` "
        + "on them, and remove the rule.";

    private static string Names(IEnumerable<string> ids) => string.Join(", ", ids.Select(id => $"'{id}'"));

    // The data type each layout set fills in, and the class of its data model, by the id of the layout set.
    private static Dictionary<string, (string DataType, string? ClassRef)> DataTypes(
        ReadFile<FormsLayoutSetsDocument>? layoutSets,
        ReadFile<FormsApplicationMetadataDocument>? metadata
    )
    {
        var classes = new Dictionary<string, List<string?>>(StringComparer.Ordinal);
        if (metadata is not null)
        {
            var parser = new V8ApplicationMetadataParser(metadata.Document);
            foreach (var entry in metadata.Document.DataTypes)
            {
                if (parser.TryParse(entry, out var dataType, out _))
                {
                    if (!classes.TryGetValue(dataType.Id, out var found))
                    {
                        found = [];
                        classes.Add(dataType.Id, found);
                    }
                    found.Add(dataType.ClassRef);
                }
            }
        }

        var sets = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        if (layoutSets is null)
            return sets;
        var setParser = new V8LayoutSetsParser(layoutSets.Document);
        foreach (var entry in layoutSets.Document.Sets)
        {
            // The app frontend takes the first layout set with an id.
            if (
                setParser.TryParse(entry, out var set, out _)
                && set.DataType is { Length: > 0 } dataType
                && !sets.ContainsKey(set.Id)
            )
                sets.Add(set.Id, (dataType, classes.GetValueOrDefault(dataType) is [var classRef] ? classRef : null));
        }
        return sets;
    }

    // What the rules of every layout set of the app work on.
    private sealed class AppRules
    {
        private readonly ValueList<OpenFile<FormsLayoutDocument>> _pages;
        private readonly ValueList<ReadFile<FormsLayoutDocument>> _sourcePages;
        private readonly ValueList<RawSource> _handlers;
        private readonly Dictionary<string, RawSource> _optionFiles;
        private readonly Dictionary<string, ValueList<FormsOption>?> _parsedOptions = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string DataType, string? ClassRef)> _dataTypes;
        private readonly Compilation _models;

        public AppRules(
            ValueList<OpenFile<FormsLayoutDocument>> pages,
            ValueList<ReadFile<FormsLayoutDocument>> sourcePages,
            ValueList<RawSource> handlers,
            ValueList<RawSource> optionFiles,
            Dictionary<string, (string DataType, string? ClassRef)> dataTypes,
            Compilation models
        )
        {
            _pages = pages;
            _sourcePages = sourcePages;
            _handlers = handlers;
            _optionFiles = optionFiles
                .Where(file => file.Path.FileName.EndsWith(".json", StringComparison.Ordinal))
                .ToDictionary(file => file.Path.FileName[..^5], StringComparer.Ordinal);
            _dataTypes = dataTypes;
            _models = models;
        }

        public LayoutSetRules LayoutSet(AppPath folder, HashSet<string> neededFields)
        {
            var layouts = folder.Combine(AppPaths.LayoutsFolderName).Value;
            var handlerPath = folder.Combine("RuleHandler.js");
            var handler = new HandlerScript(handlerPath, null, null);
            if (_handlers.FirstOrDefault(each => each.Path == handlerPath) is not { } raw)
                handler = null;
            else if (!TextContent.TryDecode(raw.Bytes.Span, out var script))
                handler = handler with { Error = "it is not UTF-8" };
            else
                handler = handler with { Read = RuleHandler.Read(script.Value, out var error), Error = error };
            var model = _dataTypes.TryGetValue(folder.FileName, out var found) ? found : default;
            return new LayoutSetRules(
                handler,
                [.. _pages.Where(page => page.Path.Directory == layouts)],
                [.. _sourcePages.Where(page => page.Path.Directory == layouts)],
                model.DataType,
                model.ClassRef is { } classRef ? DataModelFields.Of(_models, classRef) : null,
                neededFields,
                OptionList
            );
        }

        private ValueList<FormsOption>? OptionList(string id)
        {
            if (id is "" or "." or ".." || !_optionFiles.TryGetValue(id, out var raw))
                return null;
            if (_parsedOptions.TryGetValue(id, out var cached))
                return cached;
            ValueList<FormsOption>? parsed = FormsOptionsParser.TryParse(raw.Bytes.Span, out var options)
                ? options
                : null;
            _parsedOptions.Add(id, parsed);
            return parsed;
        }
    }

    // What the rules of one layout set work on: the components of its pages, the functions of its handler, and what
    // the fields of its data model can hold.
    private sealed class LayoutSetRules
    {
        private readonly Dictionary<string, Target> _components = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyList<string>> _options;
        private readonly DataModelFields? _fields;
        private readonly Dictionary<string, Conversion> _conversions = new(StringComparer.Ordinal);

        public LayoutSetRules(
            HandlerScript? handler,
            IReadOnlyList<OpenFile<FormsLayoutDocument>> pages,
            IReadOnlyList<ReadFile<FormsLayoutDocument>> sourcePages,
            string? dataType,
            DataModelFields? fields,
            HashSet<string> neededFields,
            Func<string, ValueList<FormsOption>?> optionList
        )
        {
            Handler = handler;
            _fields = fields;
            // The app frontend finds a component by its id, in the first page that has it.
            foreach (var page in pages)
            {
                var parser = new V8LayoutParser(page.Document);
                var writer = new V9LayoutWriter(page.Edit);
                foreach (var entry in page.Document.Components)
                {
                    // The layout components check says which components cannot be read.
                    if (parser.TryParse(entry, out var component, out _) && !_components.ContainsKey(component.Id))
                        _components.Add(component.Id, new Target(page.Path, entry, component, writer));
                }
            }
            _options = Options(sourcePages, dataType, neededFields, optionList);
        }

        // The handler of the layout set, or null when it has none.
        public HandlerScript? Handler { get; }

        public Target? Component(string id) => _components.GetValueOrDefault(id);

        public void Write()
        {
            foreach (var target in _components.Values)
                target.Write();
        }

        public Conversion Conversion(V8ConditionalRendering rule)
        {
            if (_conversions.TryGetValue(rule.Id, out var known))
                return known;
            var handler = Handler?.Read ?? throw new InvalidOperationException("The layout set has no handler.");
            var types = new Dictionary<string, string>(StringComparer.Ordinal);
            if (_fields is not null)
            {
                foreach (var input in rule.Inputs)
                {
                    var kind = _fields.KindOf(RulePaths.Field(input.Field), out var unresolved);
                    if (unresolved)
                        return new Conversion(
                            null,
                            new ConditionalFailure.Expression(ConditionalExpressionIssue.UnknownFieldType, input.Field)
                        );
                    if (kind is not null)
                        types[input.Name] = kind;
                }
            }
            var conversion = handler.Functions.TryGetValue(rule.Function, out var function)
                ? new ExpressionConverter(handler).Convert(
                    function,
                    [.. rule.Inputs.Select(input => (input.Name, input.Field))],
                    rule.Shows,
                    types,
                    rule.Inputs.Where(input => _options.ContainsKey(RulePaths.Field(input.Field)))
                        .ToDictionary(
                            input => input.Name,
                            input => _options[RulePaths.Field(input.Field)],
                            StringComparer.Ordinal
                        )
                )
                : new Conversion(
                    null,
                    new ConditionalFailure.Expression(ConditionalExpressionIssue.FunctionMissing, rule.Function)
                );
            _conversions.Add(rule.Id, conversion);
            return conversion;
        }

        public FormsExpression Hidden(V8ConditionalRendering rule) =>
            Conversion(rule).Hidden ?? throw new InvalidOperationException("The rule is not converted.");

        // The texts each field of the data model can hold, for a field that only components a person chooses among
        // listed options in fill in. A field that another component fills in can hold any text.
        private static Dictionary<string, IReadOnlyList<string>> Options(
            IReadOnlyList<ReadFile<FormsLayoutDocument>> pages,
            string? dataType,
            HashSet<string> neededFields,
            Func<string, ValueList<FormsOption>?> optionList
        )
        {
            if (neededFields.Count == 0)
                return [];
            var options = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var unbounded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var page in pages)
            {
                var parser = new V8LayoutParser(page.Document);
                foreach (var entry in page.Document.Components)
                {
                    // A component that cannot be read could fill in any field.
                    if (!parser.TryParse(entry, out var component, out _))
                        return [];
                    if (
                        component.SimpleBinding is not { } binding
                        || binding.DataType is { } other && other != dataType
                    )
                        continue;
                    var field = RulePaths.Field(binding.Field);
                    if (!neededFields.Contains(field) || unbounded.Contains(field))
                        continue;
                    if (KnownOptions(component, optionList) is not { } values)
                    {
                        unbounded.Add(field);
                        continue;
                    }
                    options[field] =
                    [
                        .. (options.GetValueOrDefault(field) ?? []).Concat(values).Distinct(StringComparer.Ordinal),
                    ];
                }
            }
            foreach (var field in unbounded)
                options.Remove(field);
            return options;
        }

        // The texts a person can choose among in a component, when its option source is a single known list of texts:
        // inline options, or a local options file with no query parameters supplied. Components with source, mapping, or
        // both options and optionsId have no known option list.
        private static IReadOnlyList<string>? KnownOptions(
            V8LayoutComponent component,
            Func<string, ValueList<FormsOption>?> optionList
        )
        {
            if (
                !_choosingTypes.Contains(component.Type)
                || component is not V8OptionsComponent { RemovedInV9: null or { Mapping: null } } chosen
            )
                return null;

            if (chosen.Sources is [ComponentOptionSource.Options])
            {
                return chosen.Options is { Count: > 0 } listed && listed.All(option => option.Value is not null)
                    ? [.. listed.Select(option => option.Value).OfType<string>()]
                    : null;
            }

            if (
                chosen.Sources is [ComponentOptionSource.OptionsId]
                && chosen.QueryParameters is null or { Count: 0 }
                && chosen.OptionsId is { Length: > 0 } id
                && optionList(id) is { Count: > 0 } fileOptions
                && fileOptions.All(option => option.Value is not null)
            )
            {
                return [.. fileOptions.Select(option => option.Value).OfType<string>()];
            }

            return null;
        }
    }

    // The functions of the rules of a layout set, or why they cannot be read.
    private sealed record HandlerScript(AppPath Path, RuleHandler? Read, string? Error);

    // A component a rule hides or shows, and what it is hidden by so far in this run.
    private sealed class Target(AppPath page, LayoutComponentEntry entry, V8LayoutComponent read, V9LayoutWriter writer)
    {
        private FormsExpression? _hidden = read.Hidden;

        // Hides the component also when the expression says so. A component that already says it is left as it is.
        public Evidence? Hide(FormsExpression expression)
        {
            if (Says(_hidden, expression))
                return null;
            _hidden = _hidden is null ? expression : new FormsExpression.FunctionCall("or", [_hidden, expression]);
            return new Evidence(page, entry.Range.Start.Line, read.Id);
        }

        // Writes what the component is hidden by now. A writer writes into the page as it was opened, so a component
        // that more than one rule hides is written once, with all of them.
        public void Write()
        {
            if (_hidden is { } hidden && hidden != read.Hidden)
                writer.SetHidden(entry, hidden);
        }

        private static bool Says(FormsExpression? hidden, FormsExpression expression) =>
            hidden == expression
            || hidden is FormsExpression.FunctionCall { Function: "or" } or
                && or.Arguments.Any(each => Says(each, expression));
    }
}
