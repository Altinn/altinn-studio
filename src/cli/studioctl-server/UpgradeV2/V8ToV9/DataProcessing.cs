using System.Globalization;
using System.Text.RegularExpressions;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Converts v8 data processing rules (<c>ruleConnection</c>) into v9 calculation expressions in
/// <c>App/models/{dataType}.calculation.json</c> (updating <c>{dataType}.schema.json</c> where a nullable calculation
/// needs it) and removes each converted rule from <c>RuleConfiguration.json</c>.
/// </summary>
internal sealed partial class DataProcessing : IMigration
{
    private const int MaxExpressionDepth = 56;
    private const int MaxExpressionJsonLength = 65536;

    public string Id => "layouts.calculations";
    public string Name => "Data processing rules";
    public string CleanMessage => "No layout set has data processing rules";

    public void Define(MigrationBuilder migration)
    {
        var configurations = migration.Edits(FormsAppFiles.RuleConfigurations);
        var calculations = migration.Edits(FormsAppFiles.Calculations);
        var schemas = migration.Edits(FormsAppFiles.Schemas);
        var pages = migration.Reads(FormsAppFiles.Layouts);
        var handlers = migration.Reads(FormsAppFiles.RuleHandlers);
        var optionFiles = migration.Reads(FormsAppFiles.Options);
        var processors = migration.Reads(FormsAppFiles.ConvertedProcessors);
        var layoutSets = migration.ReadsSource(FormsAppFiles.LayoutSets);
        var metadata = migration.ReadsSource(FormsAppFiles.Metadata);
        var models = migration.ReadsSource(FormsAppFiles.DataModels);
        migration.Runs(run =>
        {
            var configFiles = run.Open(configurations);
            if (configFiles.All(file => file.Document.DataProcessing.Count == 0))
                return;

            var modelInfoBySet = ResolveModels(run.Read(layoutSets), run.Read(metadata));
            var modelTrees = run.Read(models).Select(file => file.Root).ToList();
            var allPages = run.Read(pages);
            var allHandlers = run.Read(handlers).ToDictionary(file => file.Path, file => file);
            var rawOptions = run.Read(optionFiles)
                .Where(file => file.Path.FileName.EndsWith(".json", StringComparison.Ordinal))
                .ToDictionary(file => file.Path.FileName[..^5], StringComparer.Ordinal);
            var parsedOptions = new Dictionary<string, ValueList<FormsOption>?>(StringComparer.Ordinal);
            var openCalculations = run.Open(calculations).ToDictionary(file => file.Path);
            var openSchemas = run.Open(schemas).ToDictionary(file => file.Path);
            var existingProcessors = run.Read(processors).ToDictionary(file => file.Path);

            var writersByConfig = new Dictionary<AppPath, V8RuleConfigurationWriter>();
            var candidates = new List<Candidate>();

            foreach (var configFile in configFiles)
            {
                if (configFile.Document.DataProcessing.Count == 0)
                    continue;

                var parser = new V8RuleConfigurationParser(configFile.Document);
                var parsedRules = configFile
                    .Document.DataProcessing.Select(entry =>
                        parser.TryParse(entry, out V8DataProcessingRule? rule, out _)
                            ? (Entry: entry, Rule: rule)
                            : default
                    )
                    .Where(each => each.Rule is not null)
                    .ToList();
                if (parsedRules.Count == 0)
                    continue;

                var folder =
                    configFile.Path.Parent
                    ?? throw new InvalidOperationException("A rule configuration is in a folder.");
                var layoutSet = folder.FileName;
                if (!modelInfoBySet.TryGetValue(layoutSet, out var modelInfo) || modelInfo.ClassRef is null)
                {
                    foreach (var (entry, rule) in parsedRules)
                    {
                        var validRule = rule ?? throw new InvalidOperationException();
                        var at = new Evidence(configFile.Path, entry.Range.Start.Line, validRule.Id);
                        run.Report(
                            Finding.Manual(
                                "layouts.processorModel",
                                $"Layout set '{layoutSet}', rule '{validRule.Id}' ({validRule.Function}): the data model could "
                                    + "not be resolved, so the data processing rule was kept for manual migration.",
                                [at]
                            )
                        );
                    }
                    continue;
                }

                writersByConfig[configFile.Path] = new V8RuleConfigurationWriter(configFile.Edit);

                var layoutsDir = folder.Combine(AppPaths.LayoutsFolderName).Value;
                var setPages = allPages.Where(page => page.Path.Directory == layoutsDir).ToList();
                var neededFields = parsedRules
                    .SelectMany(each => each.Rule?.Inputs ?? [])
                    .Where(input => !string.IsNullOrEmpty(input.Field))
                    .Select(input => RulePaths.WithoutRowIndices(input.Field))
                    .ToHashSet(StringComparer.Ordinal);
                var inputOptions = CalculationInputOptions.Load(setPages, modelInfo.DataType, neededFields, OptionList);

                var handlerPath = folder.Combine("RuleHandler.js");
                RuleHandler? handler = null;
                if (
                    allHandlers.TryGetValue(handlerPath, out var rawHandler)
                    && TextContent.TryDecode(rawHandler.Bytes.Span, out var script)
                )
                    handler = RuleHandler.Read(script.Value, out _);

                var fields = DataModelFields.Of(modelTrees, modelInfo.ClassRef);

                foreach (var (entry, rule) in parsedRules)
                {
                    var validRule = rule ?? throw new InvalidOperationException();
                    var candidate = new Candidate(layoutSet, configFile.Path, entry, validRule, modelInfo.DataType);
                    candidates.Add(candidate);
                    TryConvertCandidate(candidate, fields, inputOptions, handler);
                }
            }

            foreach (var group in candidates.GroupBy(c => c.Model, StringComparer.Ordinal))
            {
                var rules = group.ToArray();
                DeduplicateRepeatingRules(rules);

                var schemaPath = AppPath.Parse(AppPaths.Models + "/" + group.Key + ".schema.json");
                openSchemas.TryGetValue(schemaPath, out var schemaFile);
                foreach (var rule in rules)
                {
                    if (
                        rule.NeedsNullableSchema
                        && rule.Target is { } target
                        && schemaFile is not null
                        && !schemaFile.Document.CanAllowNull(target)
                    )
                    {
                        rule.SchemaPath = schemaPath;
                        rule.Problem =
                            $"Nullable calculation output could not be resolved in the model schema '{schemaPath.Value}'.";
                    }
                }

                ConnectRules(rules);

                var calcPath = AppPath.Parse(AppPaths.Models + "/" + group.Key + ".calculation.json");
                openCalculations.TryGetValue(calcPath, out var existingCalcFile);
                var existingCalcs = new List<V9Calculation>();
                if (existingCalcFile is not null && !TryReadV9Calculations(existingCalcFile.Document, existingCalcs))
                {
                    foreach (var rule in rules)
                    {
                        rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ConfigurationUnreadable);
                        rule.Manual = true;
                    }
                    ReportNonConverted(run, rules);
                    continue;
                }

                var alreadyConverted = rules
                    .Where(rule =>
                        rule.Problem is null
                        && rule.Target is not null
                        && existingCalcs.Count(calc => calc.Field == rule.Target) == 1
                        && existingCalcs.Any(calc => calc.Field == rule.Target && calc.Expression == rule.Expression)
                    )
                    .Select(rule => rule.Target)
                    .OfType<string>()
                    .ToHashSet(StringComparer.Ordinal);

                foreach (var rule in rules)
                {
                    if (rule.Target is null)
                        continue;

                    var processorPath = ProcessorPath(rule.Layout);
                    if (existingProcessors.TryGetValue(processorPath, out var existingProcessor))
                    {
                        if (!alreadyConverted.Contains(rule.Target))
                            rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ExistingProcessor);
                        else if (ProcessorMayWrite(existingProcessor.Root, rule.Target))
                        {
                            rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ProcessorConflict);
                            rule.Manual = true;
                        }
                    }

                    foreach (var existing in existingCalcs)
                    {
                        if (alreadyConverted.Contains(existing.Field))
                            continue;
                        if (
                            Overlaps(existing.Field, rule.Target)
                            || rule.Inputs.Any(input => Overlaps(input, existing.Field))
                            || DataModelReferences(existing.Expression)
                                .Any(reference => Overlaps(reference, rule.Target))
                        )
                        {
                            rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ExpressionConflict);
                            rule.Manual = true;
                        }
                    }
                }

                PropagateRejections(rules, existingCalcs);

                var accepted = rules.Where(rule => rule.Problem is null).ToArray();
                if (accepted.Length > 0)
                {
                    var schemaUpdated = false;
                    if (schemaFile is not null)
                    {
                        var nullableFields = accepted
                            .Where(rule => rule.NeedsNullableSchema)
                            .Select(rule => rule.Target)
                            .OfType<string>()
                            .ToArray();
                        if (nullableFields.Length > 0)
                            schemaUpdated = new FormsDataModelSchemaWriter(schemaFile.Edit).AllowNull([
                                .. nullableFields,
                            ]);
                    }

                    var knownTargets = existingCalcs.Select(calc => calc.Field).ToHashSet(StringComparer.Ordinal);
                    var toAdd = new List<(string Target, FormsExpression Expression)>();
                    foreach (var rule in accepted)
                    {
                        if (rule.Target is { } target && rule.Expression is { } expression && knownTargets.Add(target))
                            toAdd.Add((target, expression));
                    }

                    if (toAdd.Count > 0)
                    {
                        var calcFile =
                            existingCalcFile ?? run.Create(calculations, calcPath, FormsCalculationsDocument.Empty);
                        var calcWriter = new V9CalculationsWriter(calcFile.Edit);
                        foreach (var (target, expression) in toAdd)
                            calcWriter.AddCalculation(target, expression);
                    }

                    foreach (var rule in accepted)
                    {
                        writersByConfig[rule.ConfigPath].RemoveRule(rule.Entry);
                        var target = rule.Target ?? string.Empty;
                        var evidence = new List<Evidence>
                        {
                            new(rule.ConfigPath, rule.Entry.Range.Start.Line, rule.Id),
                            new(calcPath, Symbol: target),
                        };
                        if (schemaUpdated && rule.NeedsNullableSchema)
                            evidence.Add(new Evidence(schemaPath, Symbol: target));
                        run.Report(
                            Finding.Changed(
                                "layouts.expressionConversions",
                                $"Converted rule '{rule.Id}' ({rule.Rule.Function}) in {rule.ConfigPath} to a "
                                    + $"calculation for '{target}' in {calcPath}, and removed the rule.",
                                [.. evidence]
                            )
                        );
                    }
                }

                ReportNonConverted(run, rules);
            }

            ValueList<FormsOption>? OptionList(string id)
            {
                if (id.Length == 0 || !rawOptions.TryGetValue(id, out var raw))
                    return null;
                if (parsedOptions.TryGetValue(id, out var cached))
                    return cached;
                ValueList<FormsOption>? parsed = FormsOptionsParser.TryParse(raw.Bytes.Span, out var options)
                    ? options
                    : null;
                parsedOptions.Add(id, parsed);
                return parsed;
            }
        });
    }

    private static void TryConvertCandidate(
        Candidate candidate,
        DataModelFields? fields,
        CalculationInputOptions inputOptions,
        RuleHandler? handler
    )
    {
        try
        {
            if (
                string.IsNullOrWhiteSpace(candidate.Model)
                || candidate.Model.Contains('/', StringComparison.Ordinal)
                || candidate.Model.Contains('\\', StringComparison.Ordinal)
            )
                throw new CalculationRejectedException(CalculationIssue.InvalidModel);

            var rule = candidate.Rule;
            if (
                rule.Outputs.Count != 1
                || rule.Outputs[0].Name != "outParam0"
                || string.IsNullOrWhiteSpace(rule.Outputs[0].Field)
            )
                throw new CalculationRejectedException(CalculationIssue.OutputCount);

            var target = rule.Outputs[0].Field;
            if (Placeholder().Matches(target).Any(match => match.Index + match.Length == target.Length))
                throw new CalculationRejectedException(CalculationIssue.RepeatingScalar);

            candidate.Target = NormalizePath(target);
            var outputType = fields?.TypeOf(candidate.Target);
            if (fields is null || outputType is null)
                throw new CalculationRejectedException(CalculationIssue.OutputType);

            var normalizedInputs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var input in rule.Inputs)
            {
                if (string.IsNullOrEmpty(input.Field))
                    continue;
                if (!SameRowScope(input.Field, target))
                    throw new CalculationRejectedException(CalculationIssue.RowScope);
                normalizedInputs[input.Name] = NormalizePath(input.Field);
            }
            candidate.NormalizedInputs = normalizedInputs;
            if (normalizedInputs.Count == 0)
                throw new CalculationRejectedException(CalculationIssue.NoInputs);

            if (handler is null || !handler.DataProcessing.TryGetValue(rule.Function, out var function))
                throw new CalculationRejectedException(CalculationIssue.MissingFunction);

            var converter = new CalculationExpressionConverter(inputOptions);
            candidate.Expression = converter.Convert(
                function,
                normalizedInputs,
                candidate.Target,
                fields,
                candidate.Model
            );
            candidate.NeedsNullableSchema =
                converter.MayReturnNull
                && outputType is "int?" or "long?" or "decimal?" or "double?" or "float?" or "bool?";

            if (candidate.Expression.Depth > MaxExpressionDepth)
                throw new CalculationRejectedException(CalculationIssue.DepthLimit);
            if (CompactJsonLength(candidate.Expression) > MaxExpressionJsonLength)
                throw new CalculationRejectedException(CalculationIssue.ExpressionSize);
        }
        catch (NotSupportedException ex)
        {
            candidate.Problem = ex.Message;
        }
    }

    private static void ConnectRules(Candidate[] rules)
    {
        for (var i = 0; i < rules.Length; i++)
        {
            var current = rules[i];
            var output = current.Target ?? RawOutput(current.Rule);
            if (output is null)
            {
                // Unknown writes could overlap any other calculation in this model.
                foreach (var other in rules)
                    Connect(current, other);
                continue;
            }
            if (current.Inputs.Any(input => Overlaps(input, output)))
                current.Problem = CalculationRejectedException.Describe(CalculationIssue.SelfReference);
            for (var j = i + 1; j < rules.Length; j++)
            {
                var other = rules[j];
                var otherOutput = other.Target ?? RawOutput(other.Rule);
                if (otherOutput is null)
                    continue;
                if (current.RepeatingGroup is not null && current.RepeatingGroup == other.RepeatingGroup)
                {
                    Connect(current, other);
                    continue;
                }
                var duplicate = Overlaps(output, otherOutput);
                var dependency = other.Inputs.Any(input => Overlaps(input, output));
                var backwards = current.Inputs.Any(input => Overlaps(input, otherOutput));
                if (!duplicate && !dependency && !backwards)
                    continue;
                Connect(current, other);
                current.Problem = CalculationRejectedException.Describe(
                    duplicate ? CalculationIssue.OverlappingTargets : CalculationIssue.SharedSnapshot
                );
            }
        }
    }

    private static void PropagateRejections(Candidate[] rules, List<V9Calculation> existingCalcs)
    {
        var rejected = new Queue<Candidate>(rules.Where(rule => rule.Problem is not null));
        while (rejected.TryDequeue(out var rule))
        {
            foreach (var connected in rule.Connected)
            {
                if (connected.Problem is null)
                {
                    connected.Problem = CalculationRejectedException.Describe(CalculationIssue.ConnectedFallback);
                    connected.Manual = rule.Manual;
                    rejected.Enqueue(connected);
                }
            }
        }

        // A matching expression can cease to be eligible when a connected rule falls back.
        // Do not give its output back to C# while the existing expression still owns it.
        foreach (var rule in rules)
        {
            if (rule.Problem is null || rule.Target is not { } target)
                continue;
            if (
                existingCalcs.Any(calculation =>
                    Overlaps(calculation.Field, target)
                    || rule.Inputs.Any(input => Overlaps(input, calculation.Field))
                    || DataModelReferences(calculation.Expression).Any(reference => Overlaps(reference, target))
                )
            )
                rule.Manual = true;
        }

        var manual = new Queue<Candidate>(rules.Where(rule => rule.Manual));
        while (manual.TryDequeue(out var rule))
        {
            foreach (var connected in rule.Connected)
            {
                if (!connected.Manual)
                {
                    connected.Manual = true;
                    manual.Enqueue(connected);
                }
            }
        }
    }

    private static void ReportNonConverted(MigrationRun run, Candidate[] rules)
    {
        foreach (var rule in rules)
        {
            if (rule.Problem is not { } problem)
                continue;
            var at = new Evidence(rule.ConfigPath, rule.Entry.Range.Start.Line, rule.Id);
            ValueList<Evidence> evidence = rule.SchemaPath is { } schemaPath ? [at, new Evidence(schemaPath)] : [at];
            if (rule.Manual)
            {
                run.Report(
                    Finding.Manual(
                        "layouts.expressionConflicts",
                        $"Layout set '{rule.Layout}', rule '{rule.Id}' ({rule.Rule.Function}): {problem} Resolve the "
                            + "conflict before migrating this rule.",
                        evidence
                    )
                );
            }
            else
            {
                run.Report(
                    Finding.Manual(
                        "layouts.expressionFallback",
                        $"Layout set '{rule.Layout}', rule '{rule.Id}' ({rule.Rule.Function}): {problem}",
                        evidence
                    )
                );
            }
        }
    }

    private static bool TryReadV9Calculations(FormsCalculationsDocument document, List<V9Calculation> result)
    {
        var parser = new V9CalculationsParser(document);
        if (!parser.TryParseList(out _))
            return false;
        foreach (var entry in document.Calculations)
        {
            if (!parser.TryParse(entry, out var calculation, out _))
                return false;
            result.Add(calculation);
        }
        return true;
    }

    // Older apps often copied the same calculation for each fixed table row. Emit one
    // repeating calculation when the expressions differ only by their own row indices.
    private static void DeduplicateRepeatingRules(IEnumerable<Candidate> candidates)
    {
        var groups = candidates
            .Where(candidate =>
                candidate.Problem is null && candidate.Target is { } target && FixedIndex().IsMatch(target)
            )
            .GroupBy(candidate => (candidate.Layout, Target: FixedIndex().Replace(candidate.Target ?? "", "[]")));
        foreach (var group in groups)
        {
            var rows = group.ToArray();
            if (
                rows.Length < 2
                || rows.Select(row => row.Target).Distinct(StringComparer.Ordinal).Count() != rows.Length
            )
                continue;
            var indices = rows.Select(row => FixedIndex().Matches(row.Target ?? "").ToArray()).ToArray();
            var varyingIndices = Enumerable
                .Range(0, indices[0].Length)
                .Where(index =>
                    indices.Select(matches => matches[index].Value).Distinct(StringComparer.Ordinal).Count() > 1
                )
                .ToHashSet();
            // Keep deliberate gaps and diagonal selections fixed. A full rectangular set of
            // equivalent rows is the legacy workaround that can become a repeating calculation.
            var dimensions = varyingIndices
                .Select(index =>
                    indices
                        .Select(matches => int.TryParse(matches[index].Value[1..^1], out var value) ? value : -1)
                        .Distinct()
                        .Order()
                        .ToArray()
                )
                .ToArray();
            if (
                dimensions.Any(values => !values.SequenceEqual(Enumerable.Range(0, values.Length)))
                || dimensions.Aggregate(1L, (count, values) => count > rows.Length ? count : count * values.Length)
                    != rows.Length
            )
                continue;
            var expressions = rows.Select(row =>
                    RebaseReferences(
                        row.Expression ?? throw new InvalidOperationException(),
                        row.Target ?? throw new InvalidOperationException(),
                        varyingIndices
                    )
                )
                .ToArray();
            if (expressions.Skip(1).Any(expression => expression != expressions[0]))
                continue;
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                var originalTarget = row.Target ?? throw new InvalidOperationException();
                row.NormalizedInputs = row.NormalizedInputs?.ToDictionary(
                    input => input.Key,
                    input => RowRelativePath(input.Value, originalTarget, varyingIndices),
                    StringComparer.Ordinal
                );
                row.Target = RowRelativePath(originalTarget, originalTarget, varyingIndices);
                row.Expression = expressions[index];
                row.RepeatingGroup = rows[0];
            }
        }
    }

    private static FormsExpression RebaseReferences(
        FormsExpression expression,
        string target,
        IReadOnlySet<int> varyingIndices
    )
    {
        if (expression is not FormsExpression.FunctionCall call)
            return expression;

        var arguments = new FormsExpression[call.Arguments.Count];
        for (var i = 0; i < call.Arguments.Count; i++)
            arguments[i] = RebaseReferences(call.Arguments[i], target, varyingIndices);

        if (
            call.Function == "dataModel"
            && arguments.Length > 0
            && arguments[0] is FormsExpression.Text { Value: var path }
        )
            arguments[0] = new FormsExpression.Text(RowRelativePath(path, target, varyingIndices));

        return new FormsExpression.FunctionCall(call.Function, [.. arguments]);
    }

    private static string RowRelativePath(string path, string target, IReadOnlySet<int> varyingIndices)
    {
        var indices = FixedIndex().Matches(target).ToArray();
        for (var index = indices.Length - 1; index >= 0; index--)
        {
            var match = indices[index];
            if (
                varyingIndices.Contains(index)
                && path.StartsWith(target[..(match.Index + match.Length)] + ".", StringComparison.Ordinal)
            )
                path = path.Remove(match.Index, match.Length);
        }
        return path;
    }

    private static bool ProcessorMayWrite(CompilationUnitSyntax syntax, string target)
    {
        if (syntax.ContainsDiagnostics)
            return true;
        foreach (var invocation in syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Set" })
                continue;
            if (
                invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression
                    is not LiteralExpressionSyntax { Token.Value: string output }
                || Overlaps(output, target)
            )
                return true;
        }
        return false;
    }

    private static AppPath ProcessorPath(string layoutSetName) =>
        AppPath.Parse(AppPaths.App + "/logic/ConvertedLegacyRules/" + ProcessorClassName(layoutSetName) + ".cs");

    internal static string ProcessorClassName(string name)
    {
        var identifier = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (identifier.Length > 0 && char.IsDigit(identifier[0]))
            identifier = "Layout" + identifier;
        return (identifier.Length == 0 ? "Legacy" : char.ToUpperInvariant(identifier[0]) + identifier[1..])
            + "DataProcessor";
    }

    private static Dictionary<string, (string DataType, string? ClassRef)> ResolveModels(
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
            if (
                setParser.TryParse(entry, out var set, out _)
                && set.DataType is { Length: > 0 } dataType
                && !sets.ContainsKey(set.Id)
            )
            {
                var classRef =
                    classes.GetValueOrDefault(dataType) is [var single] && !string.IsNullOrEmpty(single)
                        ? single
                        : null;
                sets.Add(set.Id, (dataType, classRef));
            }
        }
        return sets;
    }

    private static string? RawOutput(V8DataProcessingRule rule) =>
        rule.Outputs.Count == 1 && rule.Outputs[0].Name == "outParam0" ? rule.Outputs[0].Field : null;

    private static void Connect(Candidate left, Candidate right)
    {
        if (ReferenceEquals(left, right))
            return;
        left.Connected.Add(right);
        right.Connected.Add(left);
    }

    private static string NormalizePath(string path)
    {
        var result = Placeholder().Replace(path, "");
        if (
            result.Contains('{', StringComparison.Ordinal)
            || result.Contains('}', StringComparison.Ordinal)
            || FixedIndex().Replace(result, "").Contains('[', StringComparison.Ordinal)
            || FixedIndex().Replace(result, "").Contains(']', StringComparison.Ordinal)
        )
            throw new CalculationRejectedException(CalculationIssue.RowPlaceholder);
        return result;
    }

    private static bool SameRowScope(string input, string output)
    {
        var inputs = Placeholder().Matches(input).Select(match => input[..match.Index] + match.Value).ToArray();
        var outputs = Placeholder().Matches(output).Select(match => output[..match.Index] + match.Value).ToArray();
        return inputs.SequenceEqual(outputs.Take(inputs.Length));
    }

    private static bool Overlaps(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');
        for (var index = 0; index < Math.Min(leftParts.Length, rightParts.Length); index++)
        {
            var first = PathSegment().Match(leftParts[index]);
            var second = PathSegment().Match(rightParts[index]);
            if (!first.Success || !second.Success)
                return true;
            if (first.Groups[1].Value != second.Groups[1].Value)
                return false;
            if (
                int.TryParse(first.Groups[2].Value, CultureInfo.InvariantCulture, out var firstIndex)
                && int.TryParse(second.Groups[2].Value, CultureInfo.InvariantCulture, out var secondIndex)
                && firstIndex != secondIndex
            )
                return false;
        }
        return true;
    }

    private static IEnumerable<string> DataModelReferences(FormsExpression expression)
    {
        if (expression is not FormsExpression.FunctionCall call)
            yield break;
        if (
            call.Function == "dataModel"
            && call.Arguments.Count > 0
            && call.Arguments[0] is FormsExpression.Text { Value: var path }
        )
            yield return path;
        foreach (var child in call.Arguments)
        {
            foreach (var reference in DataModelReferences(child))
                yield return reference;
        }
    }

    private static int CompactJsonLength(FormsExpression expression) =>
        expression switch
        {
            FormsExpression.Null => 4,
            FormsExpression.Bool { Value: true } => 4,
            FormsExpression.Bool => 5,
            FormsExpression.Number { Value: var n } => n.ToString("R", CultureInfo.InvariantCulture).Length,
            FormsExpression.Text { Value: var s } => EscapedStringLength(s),
            FormsExpression.FunctionCall { Function: var fn, Arguments: var args } => 2
                + EscapedStringLength(fn)
                + args.Sum(arg => 1 + CompactJsonLength(arg)),
            _ => 0,
        };

    private static int EscapedStringLength(string text)
    {
        var length = 2;
        foreach (var ch in text)
        {
            length += ch switch
            {
                '"' or '\\' or '\b' or '\f' or '\n' or '\r' or '\t' => 2,
                < ' ' => 6,
                _ => 1,
            };
        }
        return length;
    }

    private sealed class Candidate(
        string layout,
        AppPath configPath,
        RuleEntry entry,
        V8DataProcessingRule rule,
        string model
    )
    {
        public string Layout { get; } = layout;
        public AppPath ConfigPath { get; } = configPath;
        public RuleEntry Entry { get; } = entry;
        public string Id => Rule.Id;
        public string Model { get; } = model;
        public V8DataProcessingRule Rule { get; } = rule;
        public Dictionary<string, string>? NormalizedInputs { get; set; }
        public Candidate? RepeatingGroup { get; set; }
        public string? Target { get; set; }
        public FormsExpression? Expression { get; set; }
        public string? Problem { get; set; }
        public AppPath? SchemaPath { get; set; }
        public bool Manual { get; set; }
        public bool NeedsNullableSchema { get; set; }
        public List<Candidate> Connected { get; } = [];

        public IEnumerable<string> Inputs =>
            NormalizedInputs is not null
                ? NormalizedInputs.Values.Where(value => !string.IsNullOrEmpty(value))
                : Rule.Inputs.Select(input => input.Field).Where(value => !string.IsNullOrEmpty(value));
    }

    [GeneratedRegex(@"\[\{[01]\}\]")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex FixedIndex();

    [GeneratedRegex(@"^([^\[\]]+)(?:\[([^\]]*)\])?$")]
    private static partial Regex PathSegment();
}
