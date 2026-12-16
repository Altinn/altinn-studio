using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// Model schema updates performed by <see cref="DataProcessing"/> when a converted calculation can return
/// <c>null</c>: wrapping <c>$ref</c> and constrained properties in <c>anyOf</c>, isolating shared definitions,
/// avoiding unnecessary edits, and falling back to C# when the target cannot be resolved in the schema.
/// </summary>
public sealed class DataProcessingSchemaTests
{
    private const string Normalize = "obj.a = obj.a ? +obj.a : 0; obj.b = obj.b ? +obj.b : 0;";
    private const string Sum = Normalize + "return obj.a + obj.b;";
    private const string Rules = "App/ui/form/RuleConfiguration.json";
    private const string Handler = "App/ui/form/RuleHandler.js";
    private const string CalcFile = "App/models/model.calculation.json";
    private const string SchemaFile = "App/models/model.schema.json";

    private const string ModelCode = """
        namespace TestModels
        {
            public class Root
            {
                public decimal? a { get; set; }
                public decimal? b { get; set; }
                public decimal? result { get; set; }
                public decimal? other { get; set; }
                public System.Collections.Generic.List<Root> rows { get; set; } = [];
                public System.Collections.Generic.List<Root> archivedRows { get; set; } = [];
            }
        }
        """;

    private const string DefaultProgram = """
        using Altinn.App.Core.Features;
        using Microsoft.Extensions.DependencyInjection;

        public static class Program
        {
            public static void RegisterCustomAppServices(IServiceCollection services)
            {
                services.AddControllers();
            }
        }
        """;

    [Fact]
    public async Task NullableSchemaReferencesAreWrappedWithoutChangingSharedDefinitions()
    {
        var app = App(
            """{"optional":{"selectedFunction":"optional","inputParams":{"a":"a","b":"b"},"outParams":{"outParam0":"result"}}}""",
            "var ruleHandlerObject = { optional: function(obj) { "
                + Normalize
                + " if(obj.a > 0) return obj.b; return null; } };",
            """{"type":"object","$defs":{"amount":{"type":"number"}},"properties":{"result":{"$ref":"#/$defs/amount"},"other":{"$ref":"#/$defs/amount"}}}"""
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        Assert.Single(ReadCalculations(run));
        var schema = JsonNode.Parse(run.Text(SchemaFile));
        Assert.Equal("null", schema?["properties"]?["result"]?["anyOf"]?[1]?["type"]?.GetValue<string>());
        Assert.Equal("number", schema?["$defs"]?["amount"]?["type"]?.GetValue<string>());
        Assert.Equal("#/$defs/amount", schema?["properties"]?["other"]?["$ref"]?.GetValue<string>());
    }

    [Fact]
    public async Task NullableRepeatingOutputResolvesArraysAndLocalReferences()
    {
        var app = App(
            """{"optional":{"selectedFunction":"optional","inputParams":{"a":"a","b":"b"},"outParams":{"outParam0":"rows[{0}].result"}}}""",
            "var ruleHandlerObject = { optional: function(obj) { return null; } };",
            """{"type":"object","$defs":{"row":{"type":"object","properties":{"result":{"type":"number"}}}},"properties":{"rows":{"type":"array","items":{"$ref":"#/$defs/row"}}}}"""
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        Assert.Single(ReadCalculations(run));
        var schema = JsonNode.Parse(run.Text(SchemaFile));
        Assert.Equal(
            "[\"number\",\"null\"]",
            schema?["properties"]?["rows"]?["items"]?["properties"]?["result"]?["type"]?.ToJsonString()
        );
        Assert.Equal("number", schema?["$defs"]?["row"]?["properties"]?["result"]?["type"]?.GetValue<string>());
    }

    [Fact]
    public async Task NullableRowOutputDoesNotWidenOtherUsesOfTheSameDefinition()
    {
        var app = App(
            """{"optional":{"selectedFunction":"optional","inputParams":{"a":"a","b":"b"},"outParams":{"outParam0":"rows[{0}].result"}}}""",
            "var ruleHandlerObject = { optional: obj => { return null; } };",
            """
            {"$defs":{"row":{"properties":{"result":{"type":"number"}}}},"properties":{
              "rows":{"type":"array","items":{"$ref":"#/$defs/row"}},
              "archivedRows":{"type":"array","items":{"$ref":"#/$defs/row"}}}}
            """
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        Assert.Single(ReadCalculations(run));
        var schema = JsonNode.Parse(run.Text(SchemaFile));
        Assert.Equal(
            "[\"number\",\"null\"]",
            schema?["properties"]?["rows"]?["items"]?["properties"]?["result"]?["type"]?.ToJsonString()
        );
        Assert.Equal("#/$defs/row", schema?["properties"]?["archivedRows"]?["items"]?["$ref"]?.GetValue<string>());
        Assert.Equal("number", schema?["$defs"]?["row"]?["properties"]?["result"]?["type"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("{\"type\":[\"number\"],\"enum\":[0,1]}")]
    [InlineData("{\"type\":[\"number\",\"null\"],\"enum\":[0,1]}")]
    [InlineData("{\"type\":[\"number\",\"null\"],\"const\":0}")]
    [InlineData("{\"anyOf\":[{\"type\":\"null\"},{\"type\":\"number\"}],\"not\":{\"type\":\"null\"}}")]
    [InlineData("{\"type\":[\"number\",\"null\"],\"allOf\":[{\"type\":\"number\"}]}")]
    [InlineData("{\"oneOf\":[{\"type\":\"null\"},{\"type\":[\"number\",\"null\"]}]}")]
    public async Task NullableOutputAccountsForEveryConstraint(string property)
    {
        var app = App(
            """{"optional":{"selectedFunction":"optional","inputParams":{"a":"a","b":"b"},"outParams":{"outParam0":"result"}}}""",
            "var ruleHandlerObject = { optional: obj => { return null; } };",
            "{\"properties\":{\"result\":" + property + "}}"
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        Assert.Single(ReadCalculations(run));
        var result = JsonNode.Parse(run.Text(SchemaFile))?["properties"]?["result"];
        Assert.Equal("null", result?["anyOf"]?[1]?["type"]?.GetValue<string>());
        if (property.StartsWith("{\"type\":[", StringComparison.Ordinal))
            Assert.Equal("number", result?["anyOf"]?[0]?["type"]?.GetValue<string>());
        var original = Assert.IsType<JsonObject>(JsonNode.Parse(property));
        if (original["type"] is JsonArray types)
        {
            var nonNull = types.Where(type => type?.GetValue<string>() != "null").ToArray();
            if (nonNull.Length == 1)
                original["type"] = nonNull[0]?.DeepClone();
        }
        Assert.True(JsonNode.DeepEquals(original, result?["anyOf"]?[0]), "Non-null constraints must be retained.");
    }

    [Fact]
    public async Task NullableOutputPreservesTheOriginalEnumConstraints()
    {
        var app = App(
            """{"optional":{"selectedFunction":"optional","inputParams":{"a":"a","b":"b"},"outParams":{"outParam0":"result"}}}""",
            "var ruleHandlerObject = { optional: function(obj) { return null; } };",
            """{"properties":{"result":{"type":"number","enum":[0,1]}}}"""
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        Assert.Single(ReadCalculations(run));
        var schema = JsonNode.Parse(run.Text(SchemaFile));
        Assert.Equal("[0,1]", schema?["properties"]?["result"]?["anyOf"]?[0]?["enum"]?.ToJsonString());
        Assert.Equal("null", schema?["properties"]?["result"]?["anyOf"]?[1]?["type"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("{\"type\":\"number\"}", "return 1;")]
    [InlineData("{\"type\":[\"number\",\"null\"]}", "return null;")]
    [InlineData("{\"oneOf\":[{\"type\":\"number\"},{\"$ref\":\"#/$defs/empty\"}]}", "return null;")]
    public async Task UnnecessarySchemaUpdatesAreAvoided(string property, string body)
    {
        var schema = "{\"$defs\":{\"empty\":{\"type\":\"null\"}},\"properties\":{\"result\":" + property + "}}";
        var app = App(
            """{"optional":{"selectedFunction":"optional","inputParams":{"a":"a","b":"b"},"outParams":{"outParam0":"result"}}}""",
            "var ruleHandlerObject = { optional: function(obj) { " + body + " } };",
            schema
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Equal(StepStatus.Completed, run.Step("layouts.calculations").Status);
        var calc = Assert.Single(ReadCalculations(run));
        Assert.Equal(schema, run.Text(SchemaFile));
        if (body == "return null;")
            Assert.Equal("[\"if\",true,null,\"else\",null]", ExpressionJson.Of(calc.Expression));
    }

    [Fact]
    public async Task RejectedCalculationsLeaveTheSchemaUnchanged()
    {
        const string schema = """{"type":"object","properties":{"result":{"type":"number"}}}""";
        var app = App(
            """
            {
              "first": { "selectedFunction": "optional", "inputParams": { "a": "a", "b": "b" }, "outParams": { "outParam0": "result" } },
              "second": { "selectedFunction": "sum", "inputParams": { "a": "a", "b": "b" }, "outParams": { "outParam0": "result" } }
            }
            """,
            "var ruleHandlerObject = { optional: function(obj) { return null; }, sum: function(obj) { " + Sum + " } };",
            schema
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.Equal(schema, run.Text(SchemaFile));
    }

    [Fact]
    public async Task UnresolvedNullableSchemaOutputUsesCSharpFallback()
    {
        const string schema = """{"type":"object","properties":{}}""";
        var app = App(
            """{"optional":{"selectedFunction":"optional","inputParams":{"a":"a","b":"b"},"outParams":{"outParam0":"result"}}}""",
            "var ruleHandlerObject = { optional: function(obj) { return null; } };",
            schema
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.Equal(schema, run.Text(SchemaFile));
        Assert.Contains(
            run.Step("layouts.calculations").Findings,
            f => f.Code == "layouts.expressionFallback" && f.Evidence.Any(e => e.Path == AppPath.Parse(SchemaFile))
        );
    }

    [Fact]
    public async Task SoleSchemaRootDoesNotRedirectNullableSchemaWrites()
    {
        const string schema = """{"properties":{"Root":{"properties":{"result":{"type":"integer","enum":[0,1]}}}}}""";
        var app = App(
            """{"optional":{"selectedFunction":"optional","inputParams":{"a":"a","b":"b"},"outParams":{"outParam0":"result"}}}""",
            "var ruleHandlerObject = { optional: function(obj) { return null; } };",
            schema
        );

        var run = await UpgradeRun.Of(Snapshot(app), new DataProcessing());

        Assert.Null(run.Result.Find(AppPath.Parse(CalcFile)));
        Assert.Equal(schema, run.Text(SchemaFile));
        Assert.Contains(
            run.Step("layouts.calculations").Findings,
            f => f.Code == "layouts.expressionFallback" && f.Evidence.Any(e => e.Path == AppPath.Parse(SchemaFile))
        );
    }

    private static TestApp App(string ruleConnectionJson, string handlerJs, string schemaJson) =>
        TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", ModelCode)
            .WithFile(AppPaths.Program, DefaultProgram)
            .WithFile(Rules, "{\"data\":{\"ruleConnection\":" + ruleConnectionJson + "}}")
            .WithFile(Handler, handlerJs)
            .WithFile(SchemaFile, schemaJson);

    private static AppSnapshot Snapshot(TestApp app) => UpgradeRun.Snapshot(app).Given(V8Code.Analysis, null);

    private static ValueList<V9Calculation> ReadCalculations(UpgradeRun run)
    {
        Assert.True(
            FormsCalculationsDocument.TryParse(TextContent.From(run.Text(CalcFile)).Encode(), out var document, out _)
        );
        var parser = new V9CalculationsParser(document);
        Assert.True(parser.TryParseList(out _));
        var result = new List<V9Calculation>();
        foreach (var entry in document.Calculations)
        {
            Assert.True(parser.TryParse(entry, out var calc, out _));
            result.Add(calc);
        }
        return [.. result];
    }
}
