using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;

internal sealed record CalculationMigrationResult(
    IReadOnlyDictionary<string, IReadOnlySet<string>> ConvertedRules,
    IReadOnlyList<CalculationFallback> Fallbacks,
    IReadOnlyDictionary<string, IReadOnlySet<string>> ManualRules,
    IReadOnlyList<WorkspaceEdit> Edits
);

internal static partial class CalculationMigration
{
    private sealed class Candidate(string layout, string id, string model, DataProcessingRule rule)
    {
        public string Layout { get; } = layout;
        public string Id { get; } = id;
        public string Model { get; } = model;
        public DataProcessingRule Rule { get; } = rule;
        public DataProcessingRule Paths { get; set; } = rule;
        public Candidate? RepeatingGroup { get; set; }
        public string? Target { get; set; }
        public JsonNode? Expression { get; set; }
        public string? Problem { get; set; }
        public AppPath? SchemaPath { get; set; }
        public bool Manual { get; set; }
        public bool NeedsNullableSchema { get; set; }
        public List<Candidate> Connected { get; } = [];
    }

    // Plan all layout sets together: the calculation file belongs to the data model, and two
    // processors must not independently own the same field or a connected chain of fields.
    public static CalculationMigrationResult Plan(LegacyRuleInputs inputs, Action<UpgradeFinding>? warn = null)
    {
        var app = inputs.App;
        var edits = new List<WorkspaceEdit>();
        var candidates = new List<Candidate>();
        using var reader = RuleLayoutReader.ForCalculations(app);
        foreach (var set in inputs.Sets)
        {
            if (set.Rules?.RuleConnection is not { Count: > 0 } rules)
                continue;
            var layout = set.Name;
            var model = inputs.Model(layout);
            if (model is null)
                continue; // Processor generation reports unresolved models and retains the sources.
            var types = inputs.Types(model, warn);
            var inputOptions = CalculationInputOptions.Load(reader, set.Folder, model.DataType);
            var handler = set.Handler(warn);
            foreach (var (id, rule) in rules)
            {
                var candidate = new Candidate(layout, id, model.DataType, rule);
                candidates.Add(candidate);
                try
                {
                    if (string.IsNullOrWhiteSpace(model.DataType) || !AppPath.IsSingleSegment(model.DataType))
                        throw new CalculationRejectedException(CalculationIssue.InvalidModel);
                    if (
                        rule.OutParams?.Count != 1
                        || !rule.OutParams.TryGetValue("outParam0", out var target)
                        || string.IsNullOrWhiteSpace(target)
                    )
                        throw new CalculationRejectedException(CalculationIssue.OutputCount);
                    if (Placeholder().Matches(target).Any(match => match.Index + match.Length == target.Length))
                        throw new CalculationRejectedException(CalculationIssue.RepeatingScalar);
                    candidate.Target = NormalizePath(target);
                    var outputType = types?.ResolveType(candidate.Target);
                    if (types == null || outputType == null)
                        throw new CalculationRejectedException(CalculationIssue.OutputType);
                    var normalized = new DataProcessingRule
                    {
                        SelectedFunction = rule.SelectedFunction,
                        OutParams = new() { ["outParam0"] = candidate.Target },
                        InputParams = new(),
                    };
                    foreach (var (name, input) in rule.InputParams ?? [])
                    {
                        if (string.IsNullOrEmpty(input))
                            continue;
                        if (!SameRowScope(input, target))
                            throw new CalculationRejectedException(CalculationIssue.RowScope);
                        normalized.InputParams[name] = NormalizePath(input);
                    }
                    candidate.Paths = normalized;
                    if (normalized.InputParams.Count == 0)
                        throw new CalculationRejectedException(CalculationIssue.NoInputs);
                    var function =
                        rule.SelectedFunction == null
                            ? null
                            : handler?.GetDataProcessingFunction(rule.SelectedFunction);
                    if (function == null)
                        throw new CalculationRejectedException(CalculationIssue.MissingFunction);
                    var converter = new CalculationExpressionConverter(inputOptions);
                    candidate.Expression = converter.Convert(function, normalized, types, model.DataType);
                    candidate.NeedsNullableSchema =
                        converter.MayReturnNull
                        && outputType is "int?" or "long?" or "decimal?" or "double?" or "float?" or "bool?";
                    if (ExceedsDepth(candidate.Expression, 56))
                        throw new CalculationRejectedException(CalculationIssue.DepthLimit);
                    if ((candidate.Expression?.ToJsonString().Length ?? 0) > 65536)
                        throw new CalculationRejectedException(CalculationIssue.ExpressionSize);
                }
                catch (NotSupportedException ex)
                {
                    candidate.Problem = ex.Message;
                }
                catch (JsonException)
                {
                    candidate.Problem = CalculationRejectedException.Describe(CalculationIssue.DepthLimit);
                }
            }
        }

        foreach (var group in candidates.GroupBy(c => c.Model, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(group.Key) || !AppPath.IsSingleSegment(group.Key))
                continue;
            var rules = group.ToArray();
            DeduplicateRepeatingRules(rules);
            var schema = CalculationSchema.Load(app, group.Key);
            foreach (var rule in rules)
                if (rule.NeedsNullableSchema && rule.Target is { } target && !schema.CanAllowNull(target))
                {
                    var schemaPath = app.EvidencePath(schema.FilePath);
                    rule.SchemaPath = schemaPath;
                    rule.Problem =
                        $"Nullable calculation output could not be resolved in the model schema '{schemaPath.Value}'.";
                }
            for (var i = 0; i < rules.Length; i++)
            {
                var current = rules[i];
                var output = current.Target ?? Output(current.Rule);
                if (output == null)
                {
                    // Unknown writes could overlap any other calculation in this model.
                    foreach (var other in rules)
                        Connect(current, other);
                    continue;
                }
                if (Inputs(current.Paths).Any(input => Overlaps(input, output)))
                    current.Problem = CalculationRejectedException.Describe(CalculationIssue.SelfReference);
                for (var j = i + 1; j < rules.Length; j++)
                {
                    var other = rules[j];
                    var otherOutput = other.Target ?? Output(other.Rule);
                    if (otherOutput == null)
                        continue;
                    if (current.RepeatingGroup != null && current.RepeatingGroup == other.RepeatingGroup)
                    {
                        Connect(current, other);
                        continue;
                    }
                    var duplicate = Overlaps(output, otherOutput);
                    var dependency = Inputs(other.Paths).Any(input => Overlaps(input, output));
                    var backwards = Inputs(current.Paths).Any(input => Overlaps(input, otherOutput));
                    if (!duplicate && !dependency && !backwards)
                        continue;
                    Connect(current, other);
                    current.Problem = CalculationRejectedException.Describe(
                        duplicate ? CalculationIssue.OverlappingTargets : CalculationIssue.SharedSnapshot
                    );
                }
            }

            var filePath = app.InApp("models").Combine(group.Key + ".calculation.json");
            var existingFile = app.Read(filePath);
            if (existingFile is not null)
                filePath = existingFile.Path;
            TextFile? existingDocument = null;
            if (existingFile is not null)
            {
                if (!existingFile.TryAsText(out var decoded))
                {
                    foreach (var rule in rules)
                    {
                        rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ConfigurationUnreadable);
                        rule.Manual = true;
                    }
                    continue;
                }
                existingDocument = decoded;
            }
            var sourceText = existingDocument?.Text;
            var originalContent = sourceText;
            JsonObject document;
            try
            {
                if (originalContent != null)
                    originalContent = CanonicalizeKeys(originalContent);
                document =
                    originalContent != null
                        ? JsonNode.Parse(
                            originalContent,
                            documentOptions: new()
                            {
                                CommentHandling = JsonCommentHandling.Skip,
                                AllowTrailingCommas = true,
                                AllowDuplicateProperties = false,
                            }
                        ) as JsonObject
                            ?? throw new JsonException("Expected a calculation object.")
                        : new JsonObject { ["calculations"] = new JsonArray() };
                if (
                    Property(document, "calculations") is not JsonArray items
                    || items.Any(item =>
                        item is not JsonObject definition
                        || string.IsNullOrWhiteSpace(Field(definition))
                        || PropertyName(definition, "expression") == null
                    )
                )
                    throw new JsonException("Expected a list of field and expression items.");
            }
            catch (JsonException)
            {
                foreach (var rule in rules)
                {
                    rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ConfigurationUnreadable);
                    rule.Manual = true;
                }
                continue;
            }
            var calculations = Property(document, "calculations") as JsonArray ?? throw new InvalidOperationException();
            var alreadyConverted = rules
                .Where(rule =>
                    rule.Problem == null
                    && rule.Target != null
                    && calculations.Count(item => Field(item) == rule.Target) == 1
                    && calculations.Any(item =>
                        Field(item) == rule.Target
                        && item is JsonObject definition
                        && JsonNode.DeepEquals(Property(definition, "expression"), rule.Expression)
                    )
                )
                .Select(rule => rule.Target)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var rule in rules)
            {
                if (rule.Target == null)
                    continue;
                var processorPath = DataProcessorFile.FilePath(
                    app,
                    CSharpCodeGenerator.ProcessorClassName(rule.Layout)
                );
                if (app.Exists(processorPath))
                {
                    if (!alreadyConverted.Contains(rule.Target))
                        rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ExistingProcessor);
                    else if (
                        app.Read(processorPath) is { } processorFile
                        && ProcessorMayWrite(processorFile, rule.Target)
                    )
                    {
                        rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ProcessorConflict);
                        rule.Manual = true;
                    }
                }
                foreach (var definition in calculations)
                {
                    var target = Field(definition) ?? throw new InvalidOperationException();
                    if (alreadyConverted.Contains(target))
                        continue; // A resumed upgrade may already have written this exact calculation.
                    if (
                        Overlaps(target, rule.Target)
                        || Inputs(rule.Paths).Any(input => Overlaps(input, target))
                        || References(definition).Any(input => Overlaps(input, rule.Target))
                    )
                    {
                        rule.Problem = CalculationRejectedException.Describe(CalculationIssue.ExpressionConflict);
                        rule.Manual = true;
                    }
                }
            }
            var rejected = new Queue<Candidate>(rules.Where(rule => rule.Problem != null));
            while (rejected.TryDequeue(out var rule))
                foreach (var connected in rule.Connected)
                    if (connected.Problem == null)
                    {
                        connected.Problem = CalculationRejectedException.Describe(CalculationIssue.ConnectedFallback);
                        connected.Manual = rule.Manual;
                        rejected.Enqueue(connected);
                    }
            // A matching expression can cease to be eligible when a connected rule falls back.
            // Do not give its output back to C# while the existing expression still owns it.
            foreach (var rule in rules)
            {
                if (rule.Problem == null || rule.Target is not { } target)
                    continue;
                if (
                    calculations.Any(calculation =>
                        Overlaps(Field(calculation) ?? throw new InvalidOperationException(), target)
                        || Inputs(rule.Paths)
                            .Any(input => Overlaps(input, Field(calculation) ?? throw new InvalidOperationException()))
                        || References(calculation).Any(input => Overlaps(input, target))
                    )
                )
                    rule.Manual = true;
            }
            var manual = new Queue<Candidate>(rules.Where(rule => rule.Manual));
            while (manual.TryDequeue(out var rule))
                foreach (var connected in rule.Connected)
                    if (!connected.Manual)
                    {
                        connected.Manual = true;
                        manual.Enqueue(connected);
                    }
            var accepted = rules.Where(rule => rule.Problem == null).ToArray();
            if (accepted.Length == 0)
                continue;
            var schemaEdit = schema.PlanNullableFields(
                accepted
                    .Where(rule => rule.NeedsNullableSchema)
                    .Select(rule => rule.Target ?? throw new InvalidOperationException())
            );
            if (schemaEdit is not null)
                edits.Add(schemaEdit);
            var targets = calculations.Select(Field).ToHashSet(StringComparer.Ordinal);
            var appended = new List<JsonObject>();
            foreach (var rule in accepted)
                if (rule.Target is { } target && targets.Add(target))
                {
                    var definition = Definition(target, rule.Expression);
                    calculations.Add(definition);
                    appended.Add(definition);
                }
            var content =
                originalContent == null
                    ? document.ToJsonString(UpgradeJson.Indented) + "\n"
                    : AppendDefinitions(originalContent, appended);
            // Don't rewrite an existing file on resumed upgrades unless it actually gained entries.
            if (
                sourceText is null
                || !JsonNode.DeepEquals(
                    JsonNode.Parse(
                        sourceText,
                        documentOptions: new()
                        {
                            CommentHandling = JsonCommentHandling.Skip,
                            AllowTrailingCommas = true,
                        }
                    ),
                    document
                )
            )
            {
                if (existingDocument is not { } existingDoc)
                    edits.Add(app.CreateText(filePath, content));
                else if (existingDoc.ReplacePreservingFormat(content) is { } edit)
                    edits.Add(edit);
            }
        }
        var converted = candidates
            .Where(c => c.Problem == null)
            .GroupBy(c => c.Layout, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlySet<string>)g.Select(c => c.Id).ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal
            );
        var fallbacks = new List<CalculationFallback>();
        foreach (var candidate in candidates)
            if (candidate.Problem is { } problem)
                fallbacks.Add(
                    new CalculationFallback(
                        candidate.Layout,
                        candidate.Id,
                        candidate.Rule.SelectedFunction,
                        problem,
                        candidate.Manual,
                        candidate.SchemaPath
                    )
                );
        var manualRules = candidates
            .Where(c => c.Manual)
            .GroupBy(c => c.Layout, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlySet<string>)g.Select(c => c.Id).ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal
            );
        return new(converted, fallbacks, manualRules, edits);
    }

    // Older apps often copied the same calculation for each fixed table row. Emit one
    // repeating calculation when the expressions differ only by their own row indices.
    private static void DeduplicateRepeatingRules(IEnumerable<Candidate> candidates)
    {
        var groups = candidates
            .Where(candidate =>
                candidate.Problem == null && candidate.Target is { } target && FixedIndex().IsMatch(target)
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
            var expressions = rows.Select(row => RebaseReferences(row.Expression, row.Target ?? "", varyingIndices))
                .ToArray();
            if (expressions.Skip(1).Any(expression => !JsonNode.DeepEquals(expression, expressions[0])))
                continue;
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                var originalTarget = row.Target ?? throw new InvalidOperationException();
                row.Paths.InputParams = row.Paths.InputParams?.ToDictionary(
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

    private static JsonNode? RebaseReferences(JsonNode? expression, string target, IReadOnlySet<int> varyingIndices)
    {
        if (expression is not JsonArray call)
            return expression?.DeepClone();
        var result = new JsonArray(
            call.Select(argument => RebaseReferences(argument, target, varyingIndices)).ToArray()
        );
        if (
            result.Count > 1
            && result[0]?.GetValueKind() == JsonValueKind.String
            && result[0]?.GetValue<string>() == "dataModel"
            && result[1]?.GetValueKind() == JsonValueKind.String
            && result[1]?.GetValue<string>() is { } path
        )
            result[1] = RowRelativePath(path, target, varyingIndices);
        return result;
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

    private static bool ProcessorMayWrite(AppFile file, string target)
    {
        if (!file.TryAsText(out var doc))
            return true;
        var syntax = CSharpSyntaxTree.ParseText(doc.Text).GetRoot();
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

    private static string? Field(JsonNode? definition) =>
        definition is JsonObject item
        && Property(item, "field") is JsonValue field
        && field.TryGetValue<string>(out var name)
            ? name
            : null;

    private static string? PropertyName(JsonObject value, string name)
    {
        var matches = value
            .Select(item => item.Key)
            .Where(key => key.Equals(name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length > 1)
            throw new JsonException($"Ambiguous calculation property '{name}'.");
        return matches.SingleOrDefault();
    }

    private static JsonNode? Property(JsonObject value, string name) =>
        PropertyName(value, name) is { } key ? value[key] : null;

    private static string CanonicalizeKeys(string source)
    {
        var bytes = RawTextBytes.Utf8Bytes(source);
        var reader = new Utf8JsonReader(
            bytes,
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
        );
        var replacements = new List<(int Start, int Length, string Name)>();
        var inCalculations = false;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray && reader.CurrentDepth == 1)
                inCalculations = false;
            if (reader.TokenType != JsonTokenType.PropertyName)
                continue;
            var name = reader.GetString() ?? "";
            string? canonical = null;
            if (reader.CurrentDepth == 1 && name.Equals("calculations", StringComparison.OrdinalIgnoreCase))
            {
                canonical = "calculations";
                inCalculations = true;
            }
            else if (inCalculations && reader.CurrentDepth == 3)
                canonical = name.ToLowerInvariant() switch
                {
                    "field" => "field",
                    "expression" => "expression",
                    _ => null,
                };
            if (canonical != null && name != canonical)
                replacements.Add((checked((int)reader.TokenStartIndex), reader.ValueSpan.Length + 2, canonical));
        }
        // Replace only key tokens; comments, Unicode text and expression literals stay intact.
        foreach (var (start, length, name) in replacements.AsEnumerable().Reverse())
        {
            var offset = RawTextBytes.Utf8CharCount(bytes.AsSpan(0, start));
            var count = RawTextBytes.Utf8CharCount(bytes.AsSpan(start, length));
            source = source.Remove(offset, count).Insert(offset, JsonSerializer.Serialize(name));
        }
        return source;
    }

    private static string AppendDefinitions(string source, IReadOnlyList<JsonObject> definitions)
    {
        if (definitions.Count == 0)
            return source;
        var bytes = RawTextBytes.Utf8Bytes(source);
        var reader = new Utf8JsonReader(
            bytes,
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
        );
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            reader.Read();
            if (!string.Equals(name, "calculations", StringComparison.OrdinalIgnoreCase))
            {
                reader.Skip();
                continue;
            }
            var lastValueEnd = reader.BytesConsumed;
            var hasItems = false;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                reader.Skip();
                lastValueEnd = reader.BytesConsumed;
                hasItems = true;
            }
            var close = RawTextBytes.Utf8CharCount(bytes.AsSpan(0, checked((int)reader.TokenStartIndex)));
            var last = RawTextBytes.Utf8CharCount(bytes.AsSpan(0, checked((int)lastValueEnd)));
            // The tail contains only whitespace, comments and an optional trailing comma.
            var tail = Regex.Replace(source[last..close], @"//[^\r\n]*|/\*.*?\*/", "", RegexOptions.Singleline);
            if (hasItems && !tail.Contains(','))
            {
                source = source.Insert(last, ",");
                close++;
            }
            var entries = definitions.Select(definition =>
                definition.ToJsonString(UpgradeJson.Indented).Replace("\n", "\n    ", StringComparison.Ordinal)
            );
            return source.Insert(close, "\n    " + string.Join(",\n    ", entries) + "\n  ");
        }
        throw new JsonException("Could not locate the calculation list.");
    }

    private static bool ExceedsDepth(JsonNode? node, int maxDepth)
    {
        if (node is null)
            return false;
        var stack = new Stack<(JsonNode Node, int Depth)>();
        stack.Push((node, 0));
        while (stack.TryPop(out var current))
        {
            if (current.Node is JsonArray array)
            {
                var next = current.Depth + 1;
                if (next > maxDepth)
                    return true;
                foreach (var child in array)
                    if (child is not null)
                        stack.Push((child, next));
            }
            else if (current.Node is JsonObject obj)
            {
                var next = current.Depth + 1;
                if (next > maxDepth)
                    return true;
                foreach (var (_, child) in obj)
                    if (child is not null)
                        stack.Push((child, next));
            }
        }
        return false;
    }

    private static JsonObject Definition(string field, JsonNode? expression) =>
        new() { ["field"] = field, ["expression"] = expression?.DeepClone() };

    private static string? Output(DataProcessingRule rule) =>
        rule.OutParams?.Count == 1 ? rule.OutParams.GetValueOrDefault("outParam0") : null;

    private static IEnumerable<string> Inputs(DataProcessingRule rule) =>
        (rule.InputParams?.Values.AsEnumerable() ?? []).Where(input => !string.IsNullOrEmpty(input));

    private static void Connect(Candidate left, Candidate right)
    {
        if (left == right)
            return;
        left.Connected.Add(right);
        right.Connected.Add(left);
    }

    private static string NormalizePath(string path)
    {
        var result = Placeholder().Replace(path, "");
        if (
            result.Contains('{')
            || result.Contains('}')
            || FixedIndex().Replace(result, "").Contains('[')
            || FixedIndex().Replace(result, "").Contains(']')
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
                int.TryParse(first.Groups[2].Value, out var firstIndex)
                && int.TryParse(second.Groups[2].Value, out var secondIndex)
                && firstIndex != secondIndex
            )
                return false;
        }
        return true;
    }

    private static IEnumerable<string> References(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            if (
                array.Count > 1
                && array[0]?.GetValueKind() == JsonValueKind.String
                && array[0]?.GetValue<string>() == "dataModel"
                && array[1]?.GetValueKind() == JsonValueKind.String
                && array[1]?.GetValue<string>() is { } path
            )
                yield return path;
            foreach (var child in array)
            {
                foreach (var reference in References(child))
                    yield return reference;
            }
        }
        if (node is JsonObject obj)
        {
            foreach (var child in obj.Select(property => property.Value))
            {
                foreach (var reference in References(child))
                    yield return reference;
            }
        }
    }

    [GeneratedRegex(@"\[\{[01]\}\]")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex FixedIndex();

    [GeneratedRegex(@"^([^\[\]]+)(?:\[([^\]]*)\])?$")]
    private static partial Regex PathSegment();
}
