using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// Direct tests of <see cref="CalculationExpressionConverter"/> and <see cref="CalculationInputOptions"/>: which
/// JavaScript data processing functions become v9 calculation expressions, what those expressions evaluate to, and
/// which functions or option sources are rejected.
/// </summary>
public sealed class CalculationExpressionConverterTests
{
    private const string Normalize = "obj.a = obj.a ? +obj.a : 0; obj.b = obj.b ? +obj.b : 0;";
    private const string Sum = Normalize + "return obj.a + obj.b;";

    private const string DecimalModel = """
        namespace TestModels
        {
            public class Root
            {
                public decimal? a { get; set; }
                public decimal? b { get; set; }
                public decimal? result { get; set; }
                public decimal? other { get; set; }
                public string? text { get; set; }
                public System.Collections.Generic.List<decimal> numbers { get; set; } = [];
                public System.Collections.Generic.List<Root> rows { get; set; } = [];
            }
        }
        """;

    [Theory]
    [InlineData(Sum, "{\"a\":2,\"b\":3}", 5)]
    [InlineData("return Number(2);", "{}", 2)]
    [InlineData("const Number = x => 7; return Number(2);", "{}", 7)]
    [InlineData("const Number = x => 7; const run = x => Number(2); return run(1);", "{}", 7)]
    [InlineData("const x = null; return x === null ? 1 : 0;", "{}", 1)]
    [InlineData("const x = undefined; return x === undefined ? 1 : 0;", "{}", 1)]
    [InlineData("const x = null; return x === undefined ? 1 : 0;", "{}", 0)]
    [InlineData(Sum, "{\"a\":null,\"b\":-3}", -3)]
    [InlineData(Sum, "{}", 0)]
    [InlineData("return obj.a ? 1 : 0;", "{\"a\":-0}", 0)]
    [InlineData("if (obj.a == null) return 0; return obj.a === 0 ? 1 : 0;", "{\"a\":-0}", 1)]
    [InlineData("if (obj.a == null) return 0; return obj.a !== 0 ? 1 : 0;", "{\"a\":-0}", 0)]
    [InlineData("return obj.b ? +obj.b / +obj.b : 0;", "{\"b\":-0}", 0)]
    [InlineData("var undefined = 3; return undefined;", "{}", 3)]
    [InlineData("return (obj.a ?? 0) + (obj.b ?? 0);", "{}", 0)]
    [InlineData("return (obj.a ?? 0) + (obj.b ?? 0);", "{\"a\":2,\"b\":3}", 5)]
    [InlineData("return (obj.a || 0) + (obj.b || 0);", "{\"a\":0,\"b\":3}", 3)]
    [InlineData(Sum, "{\"a\":0.25,\"b\":-0.5}", -0.25)]
    [InlineData(
        Normalize + "var total = obj.a + obj.b; if (obj.a < 0) total = total * -1; return total;",
        "{\"a\":-10,\"b\":2}",
        8,
        true
    )]
    [InlineData(
        Normalize
            + "let total = obj.a + obj.b; const limit = 10; if (obj.a >= limit) return limit; return total; debugger;",
        "{\"a\":10,\"b\":2}",
        10
    )]
    [InlineData(
        Normalize + "if (obj.a > 0 && obj.b > 0) return obj.a / obj.b; return 0;",
        "{\"a\":6,\"b\":2}",
        3,
        true
    )]
    [InlineData(
        Normalize + "if (obj.a > 0 && obj.b > 0) return obj.a / obj.b; return 0;",
        "{\"a\":6,\"b\":0}",
        0,
        true
    )]
    [InlineData("return obj.b ? +obj.b / +obj.b : 0;", "{}", 0)]
    [InlineData("return obj.b ? +obj.b / +obj.b : 0;", "{\"b\":null}", 0)]
    [InlineData(
        "if (obj.a == null || obj.b == null) return 0; const factor = 2; return (obj.a + obj.b) * factor;",
        "{\"a\":3,\"b\":2}",
        10,
        true
    )]
    [InlineData(
        "if (obj.a == null || obj.b == null) return 0; const factor = 2; return (obj.a + obj.b) * factor;",
        "{}",
        0,
        true
    )]
    [InlineData(Normalize + "return obj.a || obj.b;", "{\"a\":0,\"b\":3}", 3)]
    [InlineData(Normalize + "return obj.a && obj.b;", "{\"a\":2,\"b\":3}", 3)]
    [InlineData("globalValue = obj.a; return globalValue;", "{\"a\":7}", 7)]
    [InlineData(
        "total = 0; if (obj.a) total += +obj.a; if (obj.b) total += +obj.b; return total;",
        "{\"a\":7,\"b\":3}",
        10
    )]
    [InlineData("if (obj.a) total = 7; else total = 3; return total;", "{}", 3)]
    [InlineData("if (!+obj.a || !+obj.b) return 0; return obj.a / obj.b;", "{\"a\":6,\"b\":2}", 3, true)]
    [InlineData("if (!+obj.a || !+obj.b) return 0; return obj.a / obj.b;", "{}", 0, true)]
    [InlineData(
        "const toNumber = value => { const num = Number(value); return isNaN(num) ? 0 : num; }; return toNumber(obj.a) + toNumber(obj.b);",
        "{\"a\":7}",
        7
    )]
    [InlineData(Normalize + "obj.extra = obj.extra ? +obj.extra : 0; return obj.a + obj.extra;", "{\"a\":2}", 2)]
    [InlineData(
        "if (obj.a === undefined || obj.b === undefined) return ''; return Number(obj.a) + Number(obj.b);",
        "{}",
        0
    )]
    [InlineData(
        "if (obj.a === undefined || obj.b === undefined) return ''; return Number(obj.a) + Number(obj.b);",
        "{\"a\":2,\"b\":3}",
        5
    )]
    [InlineData("return obj.a === null ? 7 : obj.a;", "{}", 7)]
    [InlineData("const twice = n => n * 2; return twice(twice(3));", "{}", 12)]
    [InlineData("const undefined = 0; if (obj.a != undefined) return obj.a === null ? 1 : 2; return 3;", "{}", 1)]
    [InlineData("let x = 1; const g = () => x; const f = x => g(); return f(5);", "{}", 1)]
    public void ConvertedCalculationsPreserveAssignmentsBranchesAndMissingInputs(
        string body,
        string inputs,
        double expected,
        bool integerInputs = false
    )
    {
        var expression = Convert(body, integerInputs: integerInputs);
        var model = JsonNode.Parse(inputs)?.AsObject() ?? throw new InvalidOperationException();
        Assert.Equal(expected, Evaluate(expression, model));
    }

    [Theory]
    [InlineData("return null;")]
    [InlineData("if (obj.a) return obj.a;")]
    public void NullOrMissingReturnIsPreserved(string body)
    {
        var expression = Convert(body);
        Assert.NotNull(expression);
        Assert.Null(Evaluate(expression, new JsonObject()));
    }

    [Theory]
    [InlineData("return Math.floor(obj.a);")]
    [InlineData("return obj.a.toFixed(2);")]
    [InlineData("return parseFloat(obj.a);")]
    [InlineData("return obj.a / obj.b;")]
    [InlineData("return obj.missing + 1;")]
    [InlineData("return obj.a === null;")]
    [InlineData("return obj.a ? 1 : 'value';")]
    [InlineData("return Number(2); const Number = x => 7;")]
    [InlineData("return Number(2); let Number = x => 7;")]
    [InlineData("const Number = x => 7; const run = x => { return Number(2); const Number = 3; }; return run(1);")]
    [InlineData("const Number = x => 7; const run = x => { const Number = 3; return Number(2); }; return run(1);")]
    [InlineData("const Number = x => 7; const run = Number => Number(2); return run(3);")]
    [InlineData("const helper = x => 7; const run = helper => helper(2); return run(3);")]
    [InlineData("return Math.round(2); var Math = {};")]
    [InlineData("return undefined; const undefined = 7;")]
    [InlineData("const x = obj.a ? null : undefined; return x === undefined ? 1 : 0;")]
    [InlineData("const x = obj.a ? undefined : null; return x === null ? 1 : 0;")]
    [InlineData("const x = obj.a ? null : undefined; return x !== null ? 1 : 0;")]
    [InlineData("const value = obj.a ? undefined : obj.b; return value === undefined ? 0 : 1;")]
    [InlineData("const value = obj.a ? undefined : obj.b; return value + 1;")]
    [InlineData("if (obj.a) globalValue = obj.a; return globalValue;")]
    [InlineData("globalValue += obj.a; return globalValue;")]
    [InlineData("const helper = value => { obj.a = value; return value; }; return helper(1);")]
    [InlineData("const helper = value => helper(value); return helper(1);")]
    [InlineData("const value = 1; value = 2; return value;")]
    [InlineData("if (obj.a) { let value = 1; } return value;")]
    [InlineData("for (var i = 0; i < 2; i++) obj.a++; return obj.a;")]
    [InlineData("return obj.text + 'x';")]
    [InlineData("return obj.text == null ? 0 : 1;")]
    [InlineData("return obj;")]
    [InlineData(
        "const outer = x => { const Number = y => 7; return Number(x); }; const first = outer(obj.a); return first + Number(2);"
    )]
    public void UnsupportedSemanticsRequireFallback(string body)
    {
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a"] = "a",
            ["b"] = "b",
            ["text"] = "text",
        };
        Assert.Throws<CalculationRejectedException>(() => Convert(body, inputs: inputs));
    }

    [Fact]
    public void ExponentialLocalExpansionStopsBeforeAllocatingTheFullTree()
    {
        var body =
            "var total = obj.a || 0;" + string.Concat(Enumerable.Repeat("total += total;", 30)) + "return total;";
        Assert.Throws<CalculationRejectedException>(() => Convert(body));
    }

    [Fact]
    public void SmallDecimalSelfDivisionUsesTheKnownQuotient()
    {
        var expression = Convert("return obj.b ? obj.b / obj.b : 0;");
        Assert.Equal(1d, Evaluate(expression, new() { ["b"] = 1e-28 }));
    }

    [Theory]
    [InlineData("0.1", 10d)]
    [InlineData("1e-28", 1e28)]
    public void DivisionWithRepresentableDecimalLiteralDenominatorConverts(string denominator, double expected)
    {
        var expression = Convert("return 1 / " + denominator + ";");
        Assert.Equal(expected, Evaluate(expression, new JsonObject()));
    }

    [Fact]
    public void ConstantStringConcatenationPreservesTheStringResult()
    {
        var expression = Convert("return 'hello' + ' world';", target: "text");
        Assert.Equal("hello world", Evaluate(expression, new JsonObject()));
    }

    [Theory]
    [InlineData("{}", "0")]
    [InlineData("{\"a\":-0,\"b\":0}", "0")]
    [InlineData("{\"a\":7,\"b\":3}", "10")]
    public void NumericTextResultsPreserveTheStringModelType(string inputs, string expected)
    {
        var expression = Convert(Normalize + "return (obj.a + obj.b).toString();", target: "text", allInt: true);
        Assert.Equal(
            expected,
            Evaluate(expression, JsonNode.Parse(inputs)?.AsObject() ?? throw new InvalidOperationException())
        );
    }

    [Theory]
    [InlineData("return 'nu' + 'll';")]
    [InlineData("return (obj.a ? 'nu' : 'va') + 'll';")]
    public void ConcatenationThatCouldProduceReservedStringsRequiresFallback(string body)
    {
        Assert.Throws<CalculationRejectedException>(() => Convert(body, target: "text"));
    }

    [Fact]
    public void DynamicMathRoundUsesCSharpToPreserveNegativeMidpoints()
    {
        Assert.Throws<CalculationRejectedException>(() => Convert(Normalize + "return Math.round(obj.a + obj.b);"));
        Assert.Throws<CalculationRejectedException>(() => Convert("return Math.round(obj.a * 100) / 100;"));
    }

    [Theory]
    [InlineData("return Math.round(obj.a * 10) / 100;")]
    [InlineData("return Math.round(obj.a * 99.99999999999999) / 99.99999999999999;")]
    public void DifferentOrNonDecimalRoundingScalesRequireFallback(string body)
    {
        Assert.Throws<CalculationRejectedException>(() => Convert(Normalize + body));
    }

    [Fact]
    public void CollectionValuesAreNotTreatedAsScalarNumbers()
    {
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal) { ["a"] = "numbers" };
        Assert.Throws<CalculationRejectedException>(() => Convert("return obj.a ? +obj.a : 0;", inputs: inputs));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"value\":\"0\"},{\"value\":\"0\"}]")]
    [InlineData("[{\"value\":\"\"}]")]
    [InlineData("[{\"value\":\"a,b\"}]")]
    [InlineData("[{\"value\":\"Null\"}]")]
    [InlineData("[{\"value\":\"TRUE\"}]")]
    [InlineData("[{\"value\":\"false\"}]")]
    [InlineData("[{\"value\":[\"dataModel\",\"value\"]}]")]
    [InlineData("[{\"value\":\"0\",\"value\":\"1\"}]")]
    public void UnsafeOptionDomainsAreNotExpanded(string options)
    {
        var page =
            """{"data":{"layout":[{"id":"choices","type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"optionsId":"choices"}]}}""";
        Assert.Empty(LoadSelections([page], options));
    }

    [Theory]
    [InlineData("source", "{}")]
    [InlineData("queryParameters", "{\"key\":\"value\"}")]
    [InlineData("mapping", "{}")]
    [InlineData("optionsId", "[\"dataModel\",\"dynamicOptions\"]")]
    public void DynamicCheckboxOptionsAreNotExpanded(string property, string value)
    {
        var layout =
            JsonNode.Parse(
                """{"data":{"layout":[{"id":"choices","type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"optionsId":"choices"}]}}"""
            ) ?? throw new InvalidOperationException();
        layout["data"]?["layout"]?[0]?[property] = JsonNode.Parse(value);
        Assert.Empty(LoadSelections([layout.ToJsonString()], "[{\"value\":\"0\"},{\"value\":\"1\"}]"));
    }

    [Theory]
    [InlineData("Checkboxes", "[{\"value\":\"0\"},{\"value\":\"2\"}]")]
    [InlineData("Input", null)]
    public void ConflictingComponentsForTheSameFieldInvalidateTheDomain(string type, string? options)
    {
        var first =
            """{"data":{"layout":[{"id":"choices","type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"optionsId":"choices"}]}}""";
        var component = new JsonObject
        {
            ["id"] = "conflict",
            ["type"] = type,
            ["dataModelBindings"] = new JsonObject { ["simpleBinding"] = "selection" },
            ["options"] = options == null ? null : JsonNode.Parse(options),
        };
        var second = new JsonObject
        {
            ["data"] = new JsonObject { ["layout"] = new JsonArray(component) },
        }.ToJsonString();
        Assert.Empty(LoadSelections([first, second], "[{\"value\":\"0\"},{\"value\":\"1\"}]"));
    }

    [Fact]
    public void ReorderedIdenticalDomainsAreCompatibleAndCanonical()
    {
        var first =
            """{"data":{"layout":[{"id":"choices","type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"optionsId":"choices"}]}}""";
        var second =
            """{"data":{"layout":[{"id":"same","type":"Checkboxes","dataModelBindings":{"simpleBinding":{"field":"selection","dataType":"model"}},"options":[{"value":"1"},{"value":"0"}]}]}}""";
        Assert.Collection(
            LoadSelections([first, second], "[{\"value\":\"0\"},{\"value\":\"1\"}]"),
            value => Assert.Equal("0", value),
            value => Assert.Equal("1", value)
        );
    }

    [Fact]
    public void ExcessiveOptionCountAvoidsUnboundedExpansion()
    {
        var page =
            """{"data":{"layout":[{"id":"choices","type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"optionsId":"choices"}]}}""";
        var options = JsonSerializer.Serialize(
            Enumerable.Range(0, 33).Select(value => new { value = value.ToString(CultureInfo.InvariantCulture) })
        );
        Assert.Empty(LoadSelections([page], options));
    }

    [Fact]
    public void DuplicateLayoutPropertiesInvalidateTheDomainWithoutThrowing()
    {
        var page =
            """{"data":{"layout":[{"id":"choices","type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"dataModelBindings":{"simpleBinding":"selection"},"optionsId":"choices"}]}}""";
        Assert.Empty(LoadSelections([page], "[{\"value\":\"0\"},{\"value\":\"1\"}]"));
    }

    private static ValueList<string> LoadSelections(string[] pagesJson, string optionsJson)
    {
        var pages = new List<ReadFile<FormsLayoutDocument>>();
        for (var i = 0; i < pagesJson.Length; i++)
        {
            Assert.True(FormsLayoutDocument.TryParse(TextContent.From(pagesJson[i]), out var doc, out _));
            pages.Add(new ReadFile<FormsLayoutDocument>(AppPath.Parse($"App/ui/form/layouts/page{i}.json"), doc));
        }

        ValueList<FormsOption>? OptionList(string id) =>
            id == "choices" && FormsOptionsParser.TryParse(Encoding.UTF8.GetBytes(optionsJson), out var parsed)
                ? parsed
                : null;

        return CalculationInputOptions
            .Load(pages, "model", new HashSet<string>(StringComparer.Ordinal) { "selection" }, OptionList)
            .ForField("selection")
            .Selections;
    }

    private static FormsExpression Convert(
        string body,
        string target = "result",
        Dictionary<string, string>? inputs = null,
        bool integerInputs = false,
        bool allInt = false
    )
    {
        var modelCode = DecimalModel;
        if (allInt)
            modelCode = DecimalModel.Replace("decimal?", "int?", StringComparison.Ordinal);
        else if (integerInputs)
            modelCode = DecimalModel
                .Replace("decimal? a", "int? a", StringComparison.Ordinal)
                .Replace("decimal? b", "int? b", StringComparison.Ordinal);

        var syntax = CSharpSyntaxTree.ParseText(modelCode).GetCompilationUnitRoot();
        var fields =
            DataModelFields.Of(
                TestProject.Referencing().WithoutCode.AddSyntaxTrees(syntax.SyntaxTree),
                "TestModels.Root"
            ) ?? throw new InvalidOperationException();
        var handler =
            RuleHandler.Read("var ruleHandlerObject = { calculate: function(obj) { " + body + " } };", out var error)
            ?? throw new InvalidOperationException(error);
        var function = handler.DataProcessing["calculate"];
        inputs ??= new Dictionary<string, string>(StringComparer.Ordinal) { ["a"] = "a", ["b"] = "b" };
        return new CalculationExpressionConverter(new CalculationInputOptions()).Convert(
            function,
            inputs,
            target,
            fields,
            "model"
        );
    }

    // Reference evaluation of the emitted language, deliberately eager like the runtime. This catches invalid
    // inactive branches.
    internal static object? Evaluate(FormsExpression expression, JsonObject data) =>
        Evaluate(JsonNode.Parse(ExpressionJson.Of(expression)), data);

    internal static object? Evaluate(JsonNode? expression, JsonObject data)
    {
        if (expression is not JsonArray call)
            return expression?.GetValueKind() switch
            {
                JsonValueKind.Number => double.Parse(expression.ToJsonString(), CultureInfo.InvariantCulture),
                JsonValueKind.String => expression.GetValue<string>(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            };
        var name = call[0]?.GetValue<string>();
        if (name == "dataModel")
            return Evaluate(data[call[1]?.GetValue<string>() ?? ""], data);
        var args = call.Skip(1).Select(argument => Evaluate(argument, data)).ToArray();
        if (name == "if" && (args.Length != 4 || args[2] is not "else"))
            throw new InvalidOperationException("Expected the expression language's if/else syntax.");
        double Number(int index) => System.Convert.ToDouble(args[index], CultureInfo.InvariantCulture);
        return name switch
        {
            "if" => args[0] is true ? args[1] : args[3],
            "and" => args.All(argument => argument is true),
            "or" => args.Any(argument => argument is true),
            "not" => args[0] is not true,
            "equals" => Equals(args[0], args[1]),
            "notEquals" => !Equals(args[0], args[1]),
            "greaterThan" => args[0] != null && args[1] != null && Number(0) > Number(1),
            "lessThan" => args[0] != null && args[1] != null && Number(0) < Number(1),
            "greaterThanEq" => args[0] != null && args[1] != null && Number(0) >= Number(1),
            "lessThanEq" => args[0] != null && args[1] != null && Number(0) <= Number(1),
            "plus" => args.Select((_, index) => Number(index)).Sum(),
            "minus" => Number(0) - Number(1),
            "multiply" => Number(0) * Number(1),
            "divide" => Number(1) == 0 ? throw new DivideByZeroException() : Number(0) / Number(1),
            "round" => Number(0).ToString($"N{(int)Number(1)}", CultureInfo.InvariantCulture),
            "concat" => string.Concat(args),
            "stringReplace" => (args[0] as string)?.Replace(
                args[1] as string ?? "",
                args[2] as string ?? "",
                StringComparison.Ordinal
            ),
            "jmespath" when args[1] is "to_number(@)" => double.TryParse(
                args[0] as string,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var parsed
            )
                ? parsed
                : null,
            _ => throw new NotSupportedException(name),
        };
    }
}
