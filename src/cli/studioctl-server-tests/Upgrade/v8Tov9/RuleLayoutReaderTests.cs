using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.DeprecatedLayoutPropertiesMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class RuleLayoutReaderTests
{
    private const string Page = "ui/form/layouts/page.json";

    [Fact]
    public async Task ConditionsSeeOriginalBindingsAndCalculationsSeeTheAcceptedLayout()
    {
        using var app = new TempAppFolder();
        app.Write("options/numbers.json", """[{"value":"1"},{"value":"2"}]""");
        app.Write(
            Page,
            """
            {"data":{"layout":[
              {"type":"Dropdown","id":"x","dataModelBindings":{"simpleBinding":"amount"},"mapping":{},"optionsId":"numbers"},
              {"type":"Dropdown","id":"y","dataModelBindings":{"simpleBinding":"other"},"optionsId":"numbers","queryParameters":{}}
            ]}}
            """
        );

        var workspace = await LayoutMigrationWorkspace.Load(app.Root, TestContext.Current.CancellationToken);
        Assert.NotNull(workspace);
        var inputs = new LegacyRuleInputs(app.Files);
        var set = Assert.Single(inputs.Sets);
        Assert.Equal(1, DeprecatedLayoutPropertiesMigrator.Apply(workspace).FilesChanged);
        using var conditions = RuleLayoutReader.ForConditions(app.Root, _ => Assert.Fail());
        var metadata = new ConditionalRuleInputMetadata(
            inputs,
            set.Name,
            conditions,
            workspace.Documents.Select(page => page.OriginalText)
        );
        var options = metadata.GetOptions(new Dictionary<string, string> { ["x"] = "amount", ["y"] = "other" });
        Assert.Equal("y", Assert.Single(options).Key);

        FileInstallation.ApplyAll(workspace.PlanEdits(TestContext.Current.CancellationToken));
        using var calculations = RuleLayoutReader.ForCalculations(app.Root);
        var fields = CalculationInputOptions.Load(calculations, set.Folder, "model");
        Assert.True(fields.ForField("amount").Numeric);
        Assert.False(fields.ForField("other").Numeric);
    }

    [Fact]
    public void RepeatedBindingsNeedTheSameGuaranteeOnEveryRowOfTheSelectedModel()
    {
        using var app = new TempAppFolder();
        app.Write(
            Page,
            """
            {"data":{"layout":[
              {"type":"Dropdown","dataModelBindings":{"simpleBinding":"rows[0].x"},"options":[{"value":"1"}]},
              {"type":"RadioButtons","dataModelBindings":{"simpleBinding":{"field":"rows[{1}].x","dataType":"model"}},"options":[{"value":"-2e3"}]},
              {"type":"Input","dataModelBindings":{"simpleBinding":{"field":"rows.x","dataType":"other"}}},
              {"type":"Checkboxes","dataModelBindings":{"simpleBinding":"selection"},"options":[{"value":"a"}]}
            ]}}
            """
        );
        var set = Assert.Single(new LegacyRuleInputs(app.Files).Sets);
        using var reader = RuleLayoutReader.ForCalculations(app.Root);
        var before = CalculationInputOptions.Load(reader, set.Folder, "model");
        Assert.True(before.ForField("rows[{0}].x").Numeric);
        Assert.Equal("a", Assert.Single(before.ForField("selection").Selections));

        app.Write(
            "ui/form/layouts/other.json",
            """
            {"nested":[
              {"type":"Input","dataModelBindings":{"simpleBinding":"rows[2].x"}},
              {"type":"Dropdown","dataModelBindings":{"simpleBinding":"selection"},"options":[{"value":"1"}]}
            ]}
            """
        );
        var after = CalculationInputOptions.Load(reader, set.Folder, "model");
        Assert.Equal(default, after.ForField("rows.x"));
        Assert.Equal(default, after.ForField("selection"));
    }

    [Fact]
    public void APhaseReusesOneReadButPreservesEachReferenceAndItsDiagnostic()
    {
        using var app = new TempAppFolder();
        var warnings = new List<UpgradeFinding>();
        var id = new LayoutOptionSource.ById("choices");
        app.Write("options/choices.json", "[\n{\"value\":\"1\",\"value\":\"2\"}]");
        using var conditions = RuleLayoutReader.ForConditions(app.Root, warnings.Add);
        Assert.Null(conditions.ReadOptions(id));
        app.Write("options/choices.json", """[{"value":"3"}]""");
        Assert.Null(conditions.ReadOptions(id));
        Assert.Equal(2, warnings.Count);
        Assert.All(
            warnings,
            warning =>
            {
                Assert.Equal("layouts.optionsRead", warning.Code);
                Assert.Equal(NanoReadErrorKind.DuplicateKey, warning.RequireDetail<InvalidOptionsJson>().Error.Kind);
                Assert.Equal(2, Assert.Single(warning.Evidence).Line);
            }
        );

        using var calculations = RuleLayoutReader.ForCalculations(app.Root);
        var first = calculations.ReadOptions(id);
        Assert.Equal(new LayoutOptionValues(1, ["3"]), first);
        app.Write("options/choices.json", "[]");
        Assert.Same(first, calculations.ReadOptions(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("nested/list")]
    [InlineData(@"nested\list")]
    public void OnlyStandaloneOptionNamesIdentifyFiles(string id)
    {
        using var app = new TempAppFolder();
        app.Write($"options/{id}.json", """[{"value":"1"}]""");
        var source = new LayoutOptionSource.ById(id);
        using var conditions = RuleLayoutReader.ForConditions(app.Root, _ => Assert.Fail());
        using var calculations = RuleLayoutReader.ForCalculations(app.Root);
        Assert.Null(conditions.ReadOptions(source));
        Assert.Null(calculations.ReadOptions(source));
    }

    [Fact]
    public void EachPhaseUsesItsOwnJsonGrammarForBothPagesAndLists()
    {
        using var app = new TempAppFolder();
        const string page = """{/* comment */"dataModelBindings":{"simpleBinding":"x"},}""";
        app.Write("options/choices.json", """[/* comment */{"value":"1"},]""");
        var id = new LayoutOptionSource.ById("choices");
        var warnings = new List<UpgradeFinding>();
        using var conditions = RuleLayoutReader.ForConditions(app.Root, warnings.Add);
        Assert.Null(conditions.ReadPage(page));
        Assert.Null(conditions.ReadOptions(id));
        Assert.Single(warnings);
        using var calculations = RuleLayoutReader.ForCalculations(app.Root);
        Assert.Equal("x", Assert.Single(calculations.ReadPage(page) ?? []).Field);
        Assert.Equal(new LayoutOptionValues(1, ["1"]), calculations.ReadOptions(id));
    }
}
