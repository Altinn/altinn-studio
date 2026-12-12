using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class LegacyRuleInputsTests
{
    [Fact]
    public void UnreadableRulesCannotBeRetiredAsAnEmptySet()
    {
        using var app = new TempAppFolder();
        app.Write("ui/form/RuleConfiguration.json", """{"data":{},"data":{}}""");
        var form = Assert.Single(new LegacyRuleInputs(app.Root).Sets);
        Assert.Null(form.Rules);
        Assert.Throws<InvalidOperationException>(() => form.Retire().ToArray());
    }

    [Fact]
    public void AllConsumersUseTheSameDocumentsAndRetirementRejectsADifferentRevision()
    {
        using var app = new TempAppFolder();
        app.Write("ui/form/RuleConfiguration.json", """{"data":{"ruleConnection":{"sum":{}}}}""");
        app.Write("ui/form/RuleHandler.js", "// original");
        var inputs = new LegacyRuleInputs(app.Root);
        var form = Assert.Single(inputs.Sets);
        app.Write("ui/form/RuleHandler.js", "// edited");
        app.Write("ui/form/RuleConfiguration.json", "{}");
        app.Write("ui/new/RuleHandler.js", "// added later");
        Assert.NotNull(form.Rules);
        Assert.NotNull(form.Rules.RuleConnection);
        Assert.True(form.Rules.RuleConnection.ContainsKey("sum"));
        Assert.Same(form.Rules, form.Rules);
        Assert.Same(form.Handler(null), form.Handler(null));
        Assert.Single(inputs.Sets);
        Assert.Throws<IOException>(() => DocumentEdit.ApplyAll(form.Retire().ToArray()));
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
        var form = Assert.Single(new LegacyRuleInputs(app.Root).Sets);

        // Equal lengths let a stale offset look valid against the newer source.
        var changed = original.Replace("10", "99", StringComparison.Ordinal);
        app.Write(handler, changed);
        var parsed = form.Handler(null);
        Assert.NotNull(parsed);
        Assert.Equal("(function(obj) { return 10; })", parsed.GetDataProcessingFunction("amount")?.Implementation);
        Assert.Equal("obj => obj.a > 10", parsed.GetConditionalFunction("hidden")?.Implementation);

        Assert.Throws<IOException>(() => DocumentEdit.ApplyAll(form.Retire().ToArray()));
        Assert.Equal("{}", app.Read(config));
        Assert.Equal(changed, app.Read(handler));
    }
}
