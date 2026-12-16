using System.Globalization;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

internal sealed record CalculationSetInput(
    string LayoutSet,
    AppPath ConfigPath,
    string DataType,
    DataModelFields? Fields,
    CalculationInputOptions InputOptions,
    RuleHandler? Handler,
    IReadOnlyList<(RuleEntry Entry, V8DataProcessingRule Rule)> Rules
);

internal sealed record AcceptedCalculation(
    AppPath ConfigPath,
    RuleEntry Entry,
    V8DataProcessingRule Rule,
    string Target,
    bool NeedsNullableSchema
);

internal sealed record CalculationModelPlan(
    string Model,
    AppPath CalculationPath,
    AppPath SchemaPath,
    IReadOnlyList<(string Target, FormsExpression Expression)> NewCalculations,
    IReadOnlyList<string> NullableSchemaFields,
    IReadOnlyList<AcceptedCalculation> Accepted
);

internal sealed record CalculationFallback(
    string LayoutSet,
    AppPath ConfigPath,
    RuleEntry Entry,
    V8DataProcessingRule Rule,
    string Problem,
    AppPath? SchemaPath,
    bool Manual
);

internal sealed record CalculationPlan(
    IReadOnlyList<CalculationModelPlan> Models,
    IReadOnlyList<CalculationFallback> Fallbacks,
    IReadOnlyDictionary<string, IReadOnlyList<(RuleEntry Entry, V8DataProcessingRule Rule)>> PendingByLayoutSet
);

/// <summary>
/// Plans which v8 data processing rules across layout sets become v9 calculation expressions, accounting for
/// repeating-row deduplication, schema nullability, cross-rule dependencies, and conflicts with existing calculations
/// or processors.
/// </summary>
internal static partial class CalculationPlanner
{
    private const int MaxExpressionDepth = 56;
    private const int MaxExpressionJsonLength = 65536;

    public static CalculationPlan Plan(
        IReadOnlyList<CalculationSetInput> sets,
        IReadOnlyDictionary<AppPath, FormsCalculationsDocument> existingCalculations,
        IReadOnlyDictionary<AppPath, FormsDataModelSchemaDocument> existingSchemas,
        IReadOnlyDictionary<AppPath, CompilationUnitSyntax> existingCode
    )
    {
        var candidates = new List<Candidate>();
        var candidatesBySet = new List<(string LayoutSet, List<Candidate> Candidates)>(sets.Count);

        foreach (var set in sets)
        {
            var setCandidates = new List<Candidate>(set.Rules.Count);
            foreach (var (entry, rule) in set.Rules)
            {
                var candidate = new Candidate(set.LayoutSet, set.ConfigPath, entry, rule, set.DataType);
                candidates.Add(candidate);
                setCandidates.Add(candidate);
                TryConvertCandidate(candidate, set.Fields, set.InputOptions, set.Handler);
            }
            candidatesBySet.Add((set.LayoutSet, setCandidates));
        }

        var modelPlans = new List<CalculationModelPlan>();
        foreach (var group in candidates.GroupBy(c => c.Model, StringComparer.Ordinal))
        {
            var rules = group.ToArray();
            DeduplicateRepeatingRules(rules);

            var schemaPath = AppPath.Parse(AppPaths.Models + "/" + group.Key + ".schema.json");
            existingSchemas.TryGetValue(schemaPath, out var schemaDoc);
            foreach (var rule in rules)
            {
                if (
                    rule.NeedsNullableSchema
                    && rule.Target is { } target
                    && schemaDoc is not null
                    && !schemaDoc.CanAllowNull(target)
                )
                {
                    rule.SchemaPath = schemaPath;
                    rule.Problem =
                        $"Nullable calculation output could not be resolved in the model schema '{schemaPath.Value}'.";
                }
            }

            ConnectRules(rules);

            var calcPath = AppPath.Parse(AppPaths.Models + "/" + group.Key + ".calculation.json");
            existingCalculations.TryGetValue(calcPath, out var existingCalcDoc);
            var existingCalcs = new List<V9Calculation>();
            if (existingCalcDoc is not null && !TryReadV9Calculations(existingCalcDoc, existingCalcs))
            {
                foreach (var rule in rules)
                {
                    rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ConfigurationUnreadable);
                    rule.Manual = true;
                }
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

                var processorPath = ProcessorPlanner.ProcessorPath(rule.Layout);
                if (existingCode.TryGetValue(processorPath, out var existingProcessor))
                {
                    if (!alreadyConverted.Contains(rule.Target))
                        rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ExistingProcessor);
                    else if (ProcessorMayWrite(existingProcessor, rule.Target))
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
                        || DataModelReferences(existing.Expression).Any(reference => Overlaps(reference, rule.Target))
                    )
                    {
                        rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ExpressionConflict);
                        rule.Manual = true;
                    }
                }
            }

            PropagateRejections(rules, existingCalcs);

            var accepted = rules.Where(rule => rule.Problem is null).ToArray();
            if (accepted.Length == 0)
                continue;

            var nullableFields = accepted
                .Where(rule => rule.NeedsNullableSchema)
                .Select(rule => rule.Target)
                .OfType<string>()
                .ToArray();

            var knownTargets = existingCalcs.Select(calc => calc.Field).ToHashSet(StringComparer.Ordinal);
            var toAdd = new List<(string Target, FormsExpression Expression)>();
            foreach (var rule in accepted)
            {
                if (rule.Target is { } target && rule.Expression is { } expression && knownTargets.Add(target))
                    toAdd.Add((target, expression));
            }

            modelPlans.Add(
                new CalculationModelPlan(
                    group.Key,
                    calcPath,
                    schemaPath,
                    toAdd,
                    nullableFields,
                    [
                        .. accepted.Select(rule => new AcceptedCalculation(
                            rule.ConfigPath,
                            rule.Entry,
                            rule.Rule,
                            rule.Target ?? string.Empty,
                            rule.NeedsNullableSchema
                        )),
                    ]
                )
            );
        }

        var fallbacks = candidates
            .Where(candidate => candidate.Problem is not null)
            .Select(candidate => new CalculationFallback(
                candidate.Layout,
                candidate.ConfigPath,
                candidate.Entry,
                candidate.Rule,
                candidate.Problem ?? string.Empty,
                candidate.SchemaPath,
                candidate.Manual
            ))
            .ToList();

        var pendingBySet = new Dictionary<string, IReadOnlyList<(RuleEntry Entry, V8DataProcessingRule Rule)>>(
            StringComparer.Ordinal
        );
        foreach (var (layoutSet, setCandidates) in candidatesBySet)
        {
            pendingBySet[layoutSet] =
            [
                .. setCandidates.Where(c => c.Problem is not null && !c.Manual).Select(c => (c.Entry, c.Rule)),
            ];
        }

        return new CalculationPlan(modelPlans, fallbacks, pendingBySet);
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
