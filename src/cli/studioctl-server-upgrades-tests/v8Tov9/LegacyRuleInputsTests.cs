using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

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
}
