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
    public async Task RulesAndPdfUseTheSameMappingUntilItsBytesChange()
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

        var original = Assert.IsType<AppFile>(
            await app.App.Read(AppPaths.LayoutSets, TestContext.Current.CancellationToken)
        );
        Assert.NotNull(settings.LayoutSets?.Document);
        var updated = TaskBindingApps
            .FormLayout.ReadText(AppPaths.LayoutSets)
            .Replace("model", "Model", StringComparison.Ordinal);
        app.Write("ui/layout-sets.json", updated);
        var next = new TaskUiSettings(app.App);
        Assert.Equal("Model", next.FindDataTypeForTask("Task_1"));
        Assert.Equal("Other.Model", new LegacyRuleInputs(app.App).Model("form")?.FullClassRef);
        Assert.Equal("model", settings.FindDataTypeForTask("Task_1"));
        Assert.Equal("TestModels.Root", inputs.Model("form")?.FullClassRef);
        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect([original.Delete()]));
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

    // v8 skipped a rule whose function the handler object lacks. Anything that can add the member keeps the rule.
    [Theory]
    [InlineData("var ruleHandlerObject = { present: function(obj) { return 1; } };", true)]
    [InlineData("var ruleHandlerObject = { present: obj => ruleHandlerObject.other(obj) };", true)]
    [InlineData("var ruleHandlerObject = { missing: function(obj) { return 1; } };", false)]
    [InlineData("var ruleHandlerObject = { 'missing': function(obj) { return 1; } };", false)]
    [InlineData("var ruleHandlerObject = { missing: helper };", false)]
    [InlineData("var ruleHandlerObject = {}; ruleHandlerObject.missing = function(obj) { return 1; };", false)]
    [InlineData("var ruleHandlerObject = {}; ruleHandlerObject[name] = helper;", false)]
    [InlineData("var ruleHandlerObject = {}; Object.assign(ruleHandlerObject, extra);", false)]
    [InlineData("var ruleHandlerObject = {}; window.ruleHandlerObject.missing = helper;", false)]
    [InlineData("var ruleHandlerObject = { ...extra };", false)]
    [InlineData("var ruleHandlerObject = { [name]: helper };", false)]
    [InlineData("var ruleHandlerObject = {}; var ruleHandlerObject = { missing: helper };", false)]
    [InlineData("var ruleHandlerObject = {}; ruleHandlerObject = extra;", false)]
    [InlineData("var ruleHandlerObject = createHandler();", false)]
    [InlineData("var conditionalRuleHandlerObject = {};", false)]
    [InlineData("var ruleHandlerObject = { present: function(obj) { return 1; } ", false)]
    [InlineData("var ruleHandlerObject = { 'present': helper, \"__proto__\": extra };", false)]
    [InlineData("var ruleHandlerObject = {}; Object.prototype.missing = helper;", false)]
    [InlineData("var ruleHandlerObject = {}; ruleHandlerObject.__defineGetter__('missing', helper);", false)]
    [InlineData("var ruleHandlerObject = {}; globalThis.ruleHandlerObject.missing = helper;", false)]
    [InlineData("var ruleHandlerObject = {}; self.ruleHandlerObject.missing = helper;", false)]
    [InlineData("var ruleHandlerObject = {}; top.ruleHandlerObject.missing = helper;", false)]
    [InlineData("var ruleHandlerObject = {}; parent.ruleHandlerObject.missing = helper;", false)]
    [InlineData("var ruleHandlerObject = {}; frames.ruleHandlerObject.missing = helper;", false)]
    [InlineData("var ruleHandlerObject = {}; document.write(source);", false)]
    [InlineData("var ruleHandlerObject = {}; Function(source)();", false)]
    [InlineData("var ruleHandlerObject = {}; Reflect.apply(load, null, []);", false)]
    [InlineData("var ruleHandlerObject = {}; setTimeout(source);", false)]
    [InlineData("var ruleHandlerObject = {}; setInterval(source);", false)]
    [InlineData("var ruleHandlerObject = {}; [].constructor.constructor(source)();", false)]
    [InlineData("var ruleHandlerObject = {}; Object.getPrototypeOf(other).missing = helper;", false)]
    [InlineData("var ruleHandlerObject = {}; other.__defineSetter__('missing', helper);", false)]
    [InlineData("var ruleHandlerObject = {}; var shared = { parent };", false)]
    [InlineData("var ruleHandlerObject = {}; with (scope) { load(); }", false)]
    [InlineData("var ruleHandlerObject = {}; import('data:text/javascript,ruleHandlerObject.missing=1');", false)]
    public void HandlerLacksAFunctionOnlyWhenNothingCanAddIt(string script, bool lacks)
    {
        var parser = new RuleHandlerParser("RuleHandler.js");
        parser.Parse(script);

        Assert.Equal(lacks, parser.LacksDataProcessingFunction("missing"));
    }

    // v8 skipped every conditional rule while the script never created conditionalRuleHandlerObject.
    [Theory]
    [InlineData("var ruleHandlerObject = { sum: function(obj) { return obj.a; } };", true)]
    [InlineData("// No conditional rendering functions", true)]
    [InlineData("var conditionalRuleHandlerObject = {};", false)]
    [InlineData("conditionalRuleHandlerObject = {};", false)]
    [InlineData("window['conditional' + 'RuleHandlerObject'] = {};", false)]
    [InlineData("this['conditional' + 'RuleHandlerObject'] = {};", false)]
    [InlineData("eval(source);", false)]
    [InlineData("var ruleHandlerObject = {", false)]
    public void HandlerLacksTheConditionalObjectOnlyWhenNothingCanCreateIt(string script, bool lacks)
    {
        var parser = new RuleHandlerParser("RuleHandler.js");
        parser.Parse(script);

        Assert.Equal(lacks, parser.LacksConditionalObject);
    }

    // An input or helper key that shares a global's name is a property, not a way to the global object.
    [Theory]
    [InlineData("var conditionalRuleHandlerObject = { hide: function (obj) { return obj.document === 'Ja'; } };")]
    [InlineData(
        "var conditionalRuleHandlerObject = { hide: obj => true }; var conditionalRuleHandlerHelper = { hide: () => ({ parent: 'parent' }) };"
    )]
    public void HandlerWhoseKeysShareAGlobalsNameStillLacksTheFunction(string script)
    {
        var parser = new RuleHandlerParser("RuleHandler.js");
        parser.Parse(script);

        Assert.True(parser.LacksConditionalFunction("absent"));
    }

    // Each of these gives window.ruleHandlerObject a 'missing' member when v4 ran the script.
    [Theory]
    [InlineData("var ruleHandlerObject = {}; window['ruleHandlerObject'].missing = helper;")]
    [InlineData("var ruleHandlerObject = { init: function() { this.missing = helper; } }; ruleHandlerObject.init();")]
    [InlineData("var ruleHandlerObject = { __proto__: extra };")]
    [InlineData("var ruleHandlerObject = {}; eval('ruleHandlerObject.missing = helper');")]
    public void HandlerThatAddsTheMemberIndirectlyDoesNotLackIt(string script)
    {
        var parser = new RuleHandlerParser("RuleHandler.js");
        parser.Parse(script);

        Assert.False(parser.LacksDataProcessingFunction("missing"));
    }
}
