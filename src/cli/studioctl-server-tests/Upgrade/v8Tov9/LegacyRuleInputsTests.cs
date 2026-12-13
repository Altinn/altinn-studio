using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.PdfServiceTaskMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class LegacyRuleInputsTests
{
    [Fact]
    public void RulesAndPdfUseTheSameMappingUntilItsBytesChange()
    {
        using var app = new TempAppFolder();
        app.WriteRepository(TaskBindingApps.FormLayout);
        app.Write("ui/form/Settings.json", """{"pages":{"pdfLayoutName":"print"}}""");
        var inputs = new LegacyRuleInputs(app.App);
        var settings = new TaskUiSettings(app.App);
        var model = inputs.Model("form");
        Assert.NotNull(model);
        Assert.Equal("TestModels.Root", model.FullClassRef);
        Assert.Null(inputs.Model("Form"));
        Assert.Equal(model.DataType, settings.FindDataTypeForLayoutSet("form"));
        Assert.Equal(model.DataType, settings.FindDataTypeForTask("Task_1"));
        Assert.Null(settings.FindDataTypeForTask("task_1"));
        var pdf = new SourceTaskPdfLayoutResolver(settings);
        var pending = Assert.IsType<SourceTaskPdfLayout.Unresolved>(pdf.Resolve("Task_1"));
        Assert.Equal("pdf.pendingLayoutSet", pending.Finding.Code);
        Assert.Equal("form", Assert.Single(pending.Finding.Evidence).Symbol);
        Assert.Equal("print", pending.Source?.PdfLayoutName);

        var original = Assert.IsType<LayoutSetFile>(settings.LayoutSets);
        Assert.Same(original, settings.LayoutSets);
        Assert.Equal(
            original.Delete().Expected,
            Assert.IsType<LayoutSetFile>(LayoutSetFile.Read(app.Root)).Delete().Expected
        );
        var updated = TaskBindingApps
            .FormLayout.ReadText(AppPaths.LayoutSets)
            .Replace("model", "Model", StringComparison.Ordinal);
        var file = app.Write("ui/layout-sets.json", updated);
        var next = new TaskUiSettings(app.App);
        Assert.NotSame(original, next.LayoutSets);
        Assert.Equal("Model", next.FindDataTypeForTask("Task_1"));
        Assert.Equal("Other.Model", new LegacyRuleInputs(app.App).Model("form")?.FullClassRef);
        Assert.Equal("model", settings.FindDataTypeForTask("Task_1"));
        Assert.Equal("TestModels.Root", inputs.Model("form")?.FullClassRef);
        var retirement = original.Delete() with { Path = file };
        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect([retirement]));
        Assert.Equal(updated, app.Read("ui/layout-sets.json"));
    }

    [Fact]
    public void UnreadableRulesCannotBeRetiredAsAnEmptySet()
    {
        using var app = new TempAppFolder();
        app.Write("ui/form/RuleConfiguration.json", """{"data":{},"data":{}}""");
        var form = Assert.Single(new LegacyRuleInputs(app.App).Sets);
        Assert.Null(form.Rules);
        Assert.Throws<InvalidOperationException>(() => form.DeleteFiles().ToArray());
    }

    [Fact]
    public void AllConsumersUseTheSameDocumentsAndRetirementRejectsADifferentRevision()
    {
        using var app = new TempAppFolder();
        app.Write("ui/form/RuleConfiguration.json", """{"data":{"ruleConnection":{"sum":{}}}}""");
        app.Write("ui/form/RuleHandler.js", "// original");
        var inputs = new LegacyRuleInputs(app.App);
        var form = Assert.Single(inputs.Sets);
        app.Write("ui/form/RuleHandler.js", "// edited");
        app.Write("ui/form/RuleConfiguration.json", "{}");
        app.Write("ui/new/RuleHandler.js", "// added later");
        Assert.NotNull(form.Rules);
        Assert.NotNull(form.Rules.RuleConnection);
        Assert.True(form.Rules.RuleConnection.ContainsKey("sum"));
        Assert.Single(inputs.Sets);
        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect(form.DeleteFiles().ToArray()));
        Assert.Equal("{}", app.Read("ui/form/RuleConfiguration.json"));
        Assert.Equal("// edited", app.Read("ui/form/RuleHandler.js"));
        Assert.Equal("// added later", app.Read("ui/new/RuleHandler.js"));
    }

    [Fact]
    public void HandlerBodiesAndRetirementUseTheCapturedRevision()
    {
        using var app = new TempAppFolder();
        const string config = "ui/form/RuleConfiguration.json";
        const string handler = "ui/form/RuleHandler.js";
        const string original = """
            var ruleHandlerObject = { amount: function(obj) { return 10; } };
            var conditionalRuleHandlerObject = { hidden: obj => obj.a > 10 };
            """;
        app.Write(config, "{}");
        app.Write(handler, original);
        var form = Assert.Single(new LegacyRuleInputs(app.App).Sets);

        // Equal lengths let a stale offset look valid against the newer source.
        var changed = original.Replace("10", "99", StringComparison.Ordinal);
        app.Write(handler, changed);
        var parsed = form.Handler(null);
        Assert.NotNull(parsed);
        Assert.Equal("(function(obj) { return 10; })", parsed.GetDataProcessingFunction("amount")?.Implementation);
        Assert.Equal("obj => obj.a > 10", parsed.GetConditionalFunction("hidden")?.Implementation);

        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect(form.DeleteFiles().ToArray()));
        Assert.Equal("{}", app.Read(config));
        Assert.Equal(changed, app.Read(handler));
    }
}
