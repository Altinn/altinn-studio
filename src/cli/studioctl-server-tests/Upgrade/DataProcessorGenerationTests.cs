using System.Reflection;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// Direct tests of <see cref="DataProcessorGenerator"/> and <see cref="PrimitiveRuleConverter"/>: generated C# runs on
/// the typed model with the expected values, handles creation/updates/deletions once, and leaves unresolved paths out.
/// </summary>
public sealed class DataProcessorGenerationTests
{
    private const string Defaults = "obj.a = obj.a ? +obj.a : 0; obj.b = obj.b ? +obj.b : 0; ";

    [Theory]
    [InlineData(Defaults + "return (obj.a + obj.b).toString();", "{\"a\":1.5,\"b\":2}", "string?", "\"3.5\"")]
    [InlineData(
        "tall1 = obj.a ? +obj.a : 0; tall2 = obj.b ? +obj.b : 0; return 100 - (tall1 + tall2);",
        "{\"a\":30}",
        "decimal?",
        "70"
    )]
    [InlineData(
        Defaults + "if (obj.a > 0 && obj.b > 0) { return Math.round(obj.a / obj.b * 100) / 100; } else { return 0; }",
        "{\"a\":10,\"b\":3}",
        "decimal?",
        "3.33"
    )]
    [InlineData(
        Defaults + "if (obj.b == 0) return 0; return Number((obj.a / obj.b).toFixed(1));",
        "{\"a\":10,\"b\":4}",
        "decimal?",
        "2.5"
    )]
    [InlineData(
        "var flag = 0; if ((obj.a > obj.b * 1.4) && obj.b > 5000) { flag = 1; } return flag;",
        "{\"a\":8000,\"b\":5002}",
        "decimal?",
        "1"
    )]
    [InlineData("if (obj.a == null || obj.b == null) { return 0; } return obj.a - obj.b;", "{\"a\":5}", "long?", "0")]
    [InlineData(
        "let sum = 0; if (obj.s != null) { obj.s.split(',').forEach(id => { sum += obj[id] ? +obj[id] : 0; }); } return `${100 - sum}|${sum !== 100}`;",
        "{\"s\":\"a,b\",\"a\":20,\"b\":30}",
        "string?",
        "\"50|true\""
    )]
    [InlineData("return parseInt(obj.s) + parseInt(obj.t);", "{\"s\":\"12\",\"t\":\"3\"}", "string?", "\"15\"")]
    [InlineData("if (obj.s == 1) { return obj.a; } return 0;", "{\"s\":\"1\",\"a\":7}", "decimal?", "7")]
    [InlineData(
        "if (!obj.s.includes('.')) return obj.s + '.00'; return obj.s;",
        "{\"s\":\"12\"}",
        "string?",
        "\"12.00\""
    )]
    [InlineData(
        "if (!+obj.a || !+obj.b) return; return ((obj.a * obj.b) / 100).toString();",
        "{\"a\":50}",
        "string?",
        "null"
    )]
    [InlineData(
        "obj.s = obj.s ? obj.s + ' ' : ''; obj.t = obj.t ? obj.t : ''; return obj.s + obj.t;",
        "{\"s\":\"Kari\",\"t\":\"Nordmann\"}",
        "string?",
        "\"Kari Nordmann\""
    )]
    // Fractions that binary cannot hold exactly must become the decimal written in the rule, not the decimal
    // expansion of the double that JavaScript parses them to.
    [InlineData("if (obj.a == 0.1) { return 1; } return 0;", "{\"a\":0.1}", "decimal?", "1")]
    [InlineData(Defaults + "return obj.a + 1.23;", "{\"a\":1}", "decimal?", "2.23")]
    [InlineData("if (obj.a < 100.15) { return 1; } return 0;", "{\"a\":100.15}", "decimal?", "0")]
    public async Task GeneratedProcessorProducesThePlausibleResult(
        string body,
        string inputs,
        string type,
        string expected
    )
    {
        var result = await Execute(
            body,
            Required(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(inputs)),
            type
        );
        Assert.Equal(expected, JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData(0, 20)] // Updates run through IDataProcessor, and the write hook must skip them.
    [InlineData(1, 20)] // Creation runs through the write hook.
    [InlineData(2, 19)] // Deleted models are not recalculated.
    public async Task GeneratedProcessorHandlesCreationAndUpdatesExactlyOnce(int changeType, decimal expected)
    {
        Assert.Equal(expected, await Execute("return obj.a + 1;", [], "decimal?", "totals.result", changeType));
    }

    [Fact]
    public async Task FailingRuleKeepsTheCurrentValue()
    {
        // Decimal division by zero throws; the legacy rule's result is not written.
        var result = await Execute("return obj.a / obj.b;", new() { ["a"] = JsonElement.Parse("1") }, "decimal?");
        Assert.Equal(19m, result);
    }

    [Theory]
    [InlineData("missing", "totals.result")]
    [InlineData("a", "missing")]
    public void UnresolvedModelPathsFailWithoutGeneratingAStubProcessor(string input, string output)
    {
        var generated = Generate("return obj.a;", "decimal?", input, output);
        Assert.Empty(generated.ConvertedRules);
        Assert.Null(generated.GeneratedCode);
        var failure = Assert.Single(generated.FailedRules);
        Assert.Equal("first", failure.Rule.Id);
        var problem = Assert.IsType<ProcessorProblem.Unsupported>(failure.Problem);
        Assert.Equal(ProcessorIssue.UnresolvedPath, problem.Issue);
        Assert.Equal("missing", problem.Symbol);
    }

    [Fact]
    public void UnicodeLayoutNamesDoNotOverwriteAnAsciiLayoutProcessor()
    {
        Assert.NotEqual(ProcessorPlanner.ProcessorClassName("skjema"), ProcessorPlanner.ProcessorClassName("skjema-ø"));
    }

    private static string Model(string type) =>
        $$"""
            namespace TestModels
            {
                public class Root
                {
                    public decimal? a { get; set; }
                    public decimal? b { get; set; }
                    public string? s { get; set; }
                    public string? t { get; set; }
                    public Totals? totals { get; set; }
                }
                public class Totals { public {{type}} result { get; set; } }
            }
            """;

    private static GeneratedProcessor Generate(
        string body,
        string type,
        string input = "a",
        string output = "totals.result"
    )
    {
        var configJson = JsonSerializer.Serialize(
            new
            {
                data = new
                {
                    ruleConnection = new Dictionary<string, object>
                    {
                        ["first"] = new
                        {
                            selectedFunction = "calculate",
                            inputParams = new Dictionary<string, string>
                            {
                                ["a"] = input,
                                ["b"] = "b",
                                ["s"] = "s",
                                ["t"] = "t",
                            },
                            outParams = new Dictionary<string, string> { ["outParam0"] = output },
                        },
                    },
                },
            }
        );
        Assert.True(
            FormsRuleConfigurationDocument.TryParse(TextContent.From(configJson).Encode(), out var configDoc, out _)
        );
        var parser = new V8RuleConfigurationParser(configDoc);
        var entry = Assert.Single(configDoc.DataProcessing);
        Assert.True(parser.TryParse(entry, out V8DataProcessingRule? rule, out _));

        var handler =
            RuleHandler.Read("var ruleHandlerObject = { calculate: function(obj) { " + body + " } };", out var error)
            ?? throw new InvalidOperationException(error);
        var syntax = CSharpSyntaxTree.ParseText(Model(type)).GetCompilationUnitRoot();
        var fields =
            DataModelFields.Of(
                TestProject.Referencing().WithoutCode.AddSyntaxTrees(syntax.SyntaxTree),
                "TestModels.Root"
            ) ?? throw new InvalidOperationException();

        return new DataProcessorGenerator("form", "TestModels.Root", [(entry, rule)], handler, fields).Generate();
    }

    private static async Task<object?> Execute(
        string body,
        Dictionary<string, JsonElement> inputs,
        string type,
        string input = "a",
        int changeType = 0
    )
    {
        var generated = Generate(body, type, input, "totals.result");
        Assert.Empty(generated.FailedRules);
        Assert.Single(generated.ConvertedRules);
        var source = Assert.IsType<string>(generated.GeneratedCode);
        var compilation = CSharpCompilation.Create(
            "Rules_" + Guid.NewGuid().ToString("N"),
            [
                CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken),
                CSharpSyntaxTree.ParseText(Model(type), cancellationToken: TestContext.Current.CancellationToken),
                CSharpSyntaxTree.ParseText(Sdk, cancellationToken: TestContext.Current.CancellationToken),
            ],
            TestProject.Runtime,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics) + "\n" + source);
        var assembly = Assembly.Load(stream.ToArray());
        var root = Required(Activator.CreateInstance(Required(assembly.GetType("TestModels.Root"))));
        var totals = Required(Activator.CreateInstance(Required(assembly.GetType("TestModels.Totals"))));
        var result = Required(totals.GetType().GetProperty("result"));
        result.SetValue(totals, type.StartsWith("decimal", StringComparison.Ordinal) ? 19m : null);
        Required(root.GetType().GetProperty("totals")).SetValue(root, totals);
        foreach (var (name, value) in inputs)
        {
            var property = Required(root.GetType().GetProperty(name));
            property.SetValue(root, value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : value.GetString());
        }
        var run = Required(Required(assembly.GetType("Entry")).GetMethod("Run"));
        await Required((Task?)run.Invoke(null, [root, changeType]));
        return result.GetValue(totals);
    }

    private static T Required<T>(T? value)
        where T : class => value ?? throw new InvalidOperationException("Missing test value.");

    // What the upgraded project provides: SDK implicit usings and the App.Core types the processor uses.
    private const string Sdk = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Threading.Tasks;
        global using Altinn.App.Core.Features;
        namespace Altinn.App.Core.Features {
            public interface IDataWriteProcessor {
                Task ProcessDataWrite(Altinn.App.Core.Models.IInstanceDataMutator mutator, string taskId, Altinn.App.Core.Models.DataElementChanges changes, string? language);
            }
            public interface IDataProcessor {
                Task ProcessDataRead(Altinn.Platform.Storage.Interface.Models.Instance instance, Guid? dataId, object data, string? language);
                Task ProcessDataWrite(Altinn.Platform.Storage.Interface.Models.Instance instance, Guid? dataId, object data, object? previousData, string? language);
            }
        }
        namespace Altinn.Platform.Storage.Interface.Models { public class Instance { } }
        namespace Altinn.App.Core.Models {
            public enum ChangeType { Updated, Created, Deleted }
            public interface IInstanceDataMutator { }
            public class Mutator : IInstanceDataMutator { }
            public record FormDataChange(ChangeType Type, object CurrentFormData);
            public record DataElementChanges(IEnumerable<FormDataChange> FormDataChanges);
        }
        public static class Entry {
            // An update runs IDataProcessor and then the write hook, as the app does.
            public static async Task Run(object model, int changeType) {
                var processor = new Altinn.App.Logic.ConvertedLegacyRules.FormDataProcessor(
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<Altinn.App.Logic.ConvertedLegacyRules.FormDataProcessor>.Instance
                );
                if (changeType == 0)
                    await processor.ProcessDataWrite(new(), null, model, null, null);
                await processor.ProcessDataWrite(new Altinn.App.Core.Models.Mutator(), "Task_1",
                    new([new((Altinn.App.Core.Models.ChangeType)changeType, model)]), null);
            }
        }
        """;
}
