using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class NavigationValidationDomainTests
{
    [Fact]
    public void ParsesPageOrderFromOrderAndGroups()
    {
        const string flat = """{"pages":{"order":["A","B","C"]}}""";
        Assert.True(FormsUiSettingsDocument.TryParse(TextContent.From(flat), out var flatDoc, out _));
        Assert.True(new V9UiSettingsParser(flatDoc).TryParsePages(out var flatPages, out _));
        Assert.Equal(["A", "B", "C"], flatPages?.InOrder);

        const string grouped = """{"pages":{"groups":[{"order":["A","B"]},{"order":["C"]}]}}""";
        Assert.True(FormsUiSettingsDocument.TryParse(TextContent.From(grouped), out var groupedDoc, out _));
        Assert.True(new V9UiSettingsParser(groupedDoc).TryParsePages(out var groupedPages, out _));
        Assert.Equal(["A", "B", "C"], groupedPages?.InOrder);

        const string none = """{"pages":{}}""";
        Assert.True(FormsUiSettingsDocument.TryParse(TextContent.From(none), out var noneDoc, out _));
        Assert.True(new V9UiSettingsParser(noneDoc).TryParsePages(out var noPages, out _));
        Assert.Null(noPages?.InOrder);
    }

    [Fact]
    public void ParsesValidationOnNavigationFromTaskGlobalAndLegacySettings()
    {
        const string task = """{"pages":{"validationOnNavigation":{"page":"currentAndPrevious","show":["All"]}}}""";
        Assert.True(FormsUiSettingsDocument.TryParse(TextContent.From(task), out var taskDoc, out _));
        Assert.True(new V9UiSettingsParser(taskDoc).TryParsePagesValidationOnNavigation(out var taskVal, out _));
        Assert.Equal(
            new V9NavigationValidation(NavigationPageScope.CurrentAndPrevious, NavigationValidationCategories.All),
            taskVal
        );

        const string global = """{"validationOnNavigation":{"show":["Required","Invalid"]}}""";
        Assert.True(FormsUiSettingsDocument.TryParse(TextContent.From(global), out var globalDoc, out _));
        Assert.True(new V9UiSettingsParser(globalDoc).TryParseGlobalValidationOnNavigation(out var globalVal, out _));
        Assert.Equal(
            new V9NavigationValidation(
                NavigationPageScope.Current,
                NavigationValidationCategories.Required | NavigationValidationCategories.Invalid
            ),
            globalVal
        );

        const string legacy = """{"sets":[],"uiSettings":{"validationOnNavigation":{"page":"all","show":[]}}}""";
        Assert.True(FormsLayoutSetsDocument.TryParse(TextContent.From(legacy).Encode(), out var setsDoc, out _));
        Assert.True(new V8LayoutSetsParser(setsDoc).TryParseUiSettings(out var uiSettings, out _));
        Assert.NotNull(uiSettings);
        Assert.True(uiSettings.TryParseValidationOnNavigation(out var legacyVal, out _));
        Assert.Equal(
            new V9NavigationValidation(NavigationPageScope.All, NavigationValidationCategories.None),
            legacyVal
        );
    }

    [Theory]
    [InlineData("""{"validationOnNavigation":{"page":"unknown","show":["All"]}}""")]
    [InlineData("""{"validationOnNavigation":{"page":"current","show":["Unknown"]}}""")]
    [InlineData("""{"validationOnNavigation":{"page":"current","show":["1"]}}""")]
    [InlineData("""{"validationOnNavigation":{"page":"current"}}""")]
    public void InvalidValidationOnNavigationGivesAProblem(string json)
    {
        Assert.True(FormsUiSettingsDocument.TryParse(TextContent.From(json), out var doc, out _));
        Assert.False(new V9UiSettingsParser(doc).TryParseGlobalValidationOnNavigation(out _, out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void ParsesPageHiddenStateShownPageScopeAndCustomButtonActions()
    {
        const string layout = """
            {
              "data": {
                "hidden": true,
                "validationOnNavigation": { "page": "all", "show": ["Required"] },
                "layout": [
                  {
                    "id": "custom",
                    "type": "CustomButton",
                    "actions": [
                      { "id": "save", "type": "ServerAction" },
                      {
                        "id": "nextPage",
                        "type": "ClientAction",
                        "validation": { "page": "currentAndPrevious", "show": ["All"] }
                      }
                    ]
                  }
                ]
              }
            }
            """;

        Assert.True(FormsLayoutDocument.TryParse(TextContent.From(layout), out var doc, out _));
        var parser = new V8LayoutParser(doc);
        Assert.True(parser.TryParsePage(out var page, out _));
        Assert.True(page.IsHidden);
        Assert.True(page.CanBeHidden);
        Assert.NotNull(page.ValidationOnNavigation);
        Assert.Equal("all", page.ValidationOnNavigation.Page);
        Assert.True(V9NavigationValidation.TryParse(page.ValidationOnNavigation, out var pageVal));
        Assert.Equal(NavigationPageScope.All, pageVal.Page);
        Assert.Equal(NavigationValidationCategories.Required, pageVal.Categories);

        Assert.True(parser.TryParse(doc.Components[0], out var component, out _));
        var button = Assert.IsType<V8CustomButton>(component);
        Assert.Equal(2, button.Actions.Count);
        Assert.Equal(
            (0, "save", "ServerAction", (V8ShownValidations?)null),
            (button.Actions[0].Index, button.Actions[0].Id, button.Actions[0].Type, button.Actions[0].Validation)
        );
        Assert.Equal(
            (1, "nextPage", "ClientAction"),
            (button.Actions[1].Index, button.Actions[1].Id, button.Actions[1].Type)
        );
        var actionValidation = button.Actions[1].Validation;
        Assert.NotNull(actionValidation);
        Assert.Equal("currentAndPrevious", actionValidation.Page);
        Assert.Single(button.Actions.Select(action => action.Validation).OfType<V8ShownValidations>());
    }

    [Fact]
    public void PageWithHiddenExpressionCanBeHiddenButIsNotAlwaysHidden()
    {
        const string layout = """
            {
              "data": {
                "hidden": ["equals", ["dataModel", "Model.Hide"], true],
                "layout": []
              }
            }
            """;

        Assert.True(FormsLayoutDocument.TryParse(TextContent.From(layout), out var doc, out _));
        Assert.True(new V8LayoutParser(doc).TryParsePage(out var page, out _));
        Assert.True(page.CanBeHidden);
        Assert.False(page.IsHidden);
    }
}
