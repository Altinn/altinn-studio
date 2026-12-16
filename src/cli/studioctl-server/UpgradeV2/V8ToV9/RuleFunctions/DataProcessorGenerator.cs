using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

internal sealed record FailedProcessorRule(RuleEntry Entry, V8DataProcessingRule Rule, ProcessorProblem Problem);

internal sealed record GeneratedProcessor(
    string ClassName,
    string? GeneratedCode,
    ValueList<RuleEntry> ConvertedRules,
    ValueList<FailedProcessorRule> FailedRules
);

/// <summary>
/// Generates a C# data processor class for the data processing rules of a layout set that could not become calculation
/// expressions. Only rules that convert cleanly are emitted; rules that fail stay in <c>RuleConfiguration.json</c>.
/// </summary>
internal sealed class DataProcessorGenerator(
    string layoutSetName,
    string modelClassRef,
    IReadOnlyList<(RuleEntry Entry, V8DataProcessingRule Rule)> rules,
    RuleHandler handler,
    DataModelFields? fields
)
{
    internal const string GeneratedFolder = "ConvertedLegacyRules";
    internal const string GeneratedNamespace = "Altinn.App.Logic." + GeneratedFolder;

    public GeneratedProcessor Generate()
    {
        var className = ProcessorPlanner.ProcessorClassName(layoutSetName);
        var separator = modelClassRef.LastIndexOf('.');
        var modelClass = separator >= 0 ? modelClassRef[(separator + 1)..] : modelClassRef;
        var modelNamespace = separator > 0 ? modelClassRef[..separator] : null;

        var names = new HashSet<string>(StringComparer.Ordinal) { "Calculate", "Run", "ToNumber" };
        var convertedEntries = new List<RuleEntry>();
        var failed = new List<FailedProcessorRule>();
        var methods = new List<RuleMethod>();
        var usesToNumber = false;

        foreach (var (entry, rule) in rules)
        {
            var function = handler.DataProcessing.GetValueOrDefault(rule.Function);
            try
            {
                var inputs = rule.Inputs.Where(input => !string.IsNullOrEmpty(input.Field)).ToArray();
                if (inputs.Length == 0)
                    throw new ProcessorRejectedException(ProcessorIssue.NoInputs);

                var outputParam = rule.Outputs.FirstOrDefault(output => output.Name == "outParam0");
                if (outputParam is null || string.IsNullOrEmpty(outputParam.Field))
                    throw new ProcessorRejectedException(ProcessorIssue.OutputCount);

                var outputPath = outputParam.Field;
                var output = Member(outputPath);
                if (output.Write is not { } write)
                    throw new ProcessorRejectedException(ProcessorIssue.RepeatedOutput, outputPath);
                if (function is null)
                    throw new ProcessorRejectedException(ProcessorIssue.MissingHandler);

                var converter = new PrimitiveRuleConverter(
                    inputs.ToDictionary(input => input.Name, input => Member(input.Field), StringComparer.Ordinal),
                    output.Type
                );
                var body = converter.Convert(function.Ast);
                usesToNumber |= converter.UsesToNumber;

                // Name the method after the output property, or its parent for generic names such as value.
                var properties = outputPath.Split('.');
                var property =
                    properties.Length > 1 && properties[^1] is "value" or "Value" ? properties[^2] : properties[^1];
                var converted = new ConvertedRule(MethodName(property, names), outputPath, write, output.Type, body);
                methods.Add(new RuleMethod(rule, function.Implementation, converted));
                convertedEntries.Add(entry);
            }
            catch (NotSupportedException error)
            {
                ProcessorProblem problem = error is ProcessorRejectedException rejected
                    ? rejected.Problem
                    : new ProcessorProblem.ToolError(error.Message);
                failed.Add(new FailedProcessorRule(entry, rule, problem));
            }
        }

        if (methods.Count == 0)
            return new GeneratedProcessor(className, null, [], [.. failed]);

        var code = new IndentedStringBuilder();
        code.AppendLine("using System.Globalization;");
        code.AppendLine("using Altinn.Platform.Storage.Interface.Models;");
        if (!string.IsNullOrEmpty(modelNamespace))
            code.AppendLine($"using {modelNamespace};");
        code.AppendLine("using Altinn.App.Core.Models;");
        code.AppendLine("using Microsoft.Extensions.Logging;");
        code.AppendLine("#nullable enable");
        code.AppendLine($"namespace {GeneratedNamespace};");
        // IDataProcessor runs before the app's own processors, which may use the calculated values.
        code.AppendLine($"public class {className}(ILogger<{className}> logger) : IDataProcessor, IDataWriteProcessor");
        code.OpenBrace();
        code.AppendLine(
            "public Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language)"
        );
        code.OpenBrace();
        code.AppendLine($"if (data is {modelClass} model)");
        code.AppendLine("    Calculate(model);");
        code.AppendLine("return Task.CompletedTask;");
        code.CloseBrace();
        code.AppendLine(
            "public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language) => Task.CompletedTask;"
        );
        // IDataProcessor handles updates. This hook covers form data created with the instance.
        code.AppendLine(
            "public Task ProcessDataWrite(IInstanceDataMutator instanceDataMutator, string taskId, DataElementChanges changes, string? language)"
        );
        code.OpenBrace();
        code.AppendLine("foreach (var change in changes.FormDataChanges)");
        code.AppendLine($"    if (change.Type == ChangeType.Created && change.CurrentFormData is {modelClass} model)");
        code.AppendLine("        Calculate(model);");
        code.AppendLine("return Task.CompletedTask;");
        code.CloseBrace();
        AppendRules(code, modelClass, methods, usesToNumber);
        code.CloseBrace();

        return new GeneratedProcessor(className, code.ToString(), [.. convertedEntries], [.. failed]);
    }

    private static void AppendRules(
        IndentedStringBuilder code,
        string model,
        List<RuleMethod> methods,
        bool usesToNumber
    )
    {
        code.AppendLine("// Converted from legacy JavaScript calculation rules. Review the code and test the app.");
        code.AppendLine($"private void Calculate({model} model)");
        code.OpenBrace();
        foreach (var method in methods)
        {
            var rule = method.Converted;
            code.AppendLine(
                $"Run({PrimitiveRuleConverter.Quote(rule.Field)}, () => {rule.Write} = {rule.Name}(model));"
            );
        }
        code.CloseBrace();
        code.AppendLine("// A legacy rule that failed wrote nothing, so a failing rule keeps the current value.");
        code.AppendLine("private void Run(string field, Action rule)");
        code.OpenBrace();
        code.AppendLine("try");
        code.AppendLine("{");
        code.AppendLine("    rule();");
        code.AppendLine("}");
        code.AppendLine("catch (Exception error)");
        code.AppendLine("{");
        code.AppendLine("    logger.LogWarning(error, \"Converted legacy rule for {Field} failed\", field);");
        code.AppendLine("}");
        code.CloseBrace();
        foreach (var method in methods)
        {
            code.AppendLine();
            var inputs = string.Join(
                ", ",
                method
                    .Rule.Inputs.Where(input => !string.IsNullOrEmpty(input.Field))
                    .Select(input => $"{input.Name} = {input.Field}")
            );
            var outPath = method.Rule.Outputs.FirstOrDefault(output => output.Name == "outParam0")?.Field;
            Comment(code, $"Rule {method.Rule.Id} ({method.Rule.Function}): {inputs} -> {outPath}");
            Comment(code, method.Function);
            var rule = method.Converted;
            code.AppendLine($"private static {rule.Type} {rule.Name}({model} model)");
            code.OpenBrace();
            foreach (var line in rule.Body.TrimEnd('\n').Split('\n'))
                code.AppendLine(line);
            code.CloseBrace();
        }
        if (usesToNumber)
        {
            code.AppendLine();
            foreach (var line in PrimitiveRuleConverter.ToNumberHelper.Split('\n'))
                code.AppendLine(line);
        }
    }

    private ModelMember Member(string path)
    {
        if (path.Contains('{', StringComparison.Ordinal))
            throw new ProcessorRejectedException(ProcessorIssue.RowContext, path);
        return fields?.MemberOf(path) ?? throw new ProcessorRejectedException(ProcessorIssue.UnresolvedPath, path);
    }

    private static string MethodName(string property, HashSet<string> names)
    {
        var name = new string(property.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        return PrimitiveRuleConverter.Unique(char.ToUpperInvariant(name[0]) + name[1..], names);
    }

    private static void Comment(IndentedStringBuilder code, string value)
    {
        foreach (var line in value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            code.AppendLine("// " + line);
    }

    private sealed record RuleMethod(V8DataProcessingRule Rule, string Function, ConvertedRule Converted);

    private sealed record ConvertedRule(string Name, string Field, string Write, string Type, string Body);
}
