using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class BindingNamesTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task APersonLookupAndARepeatingGroupGetTheBindingNamesThatV9Knows()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  "data": {
                    "layout": [
                      { "id": "person", "type": "PersonLookup", "dataModelBindings": { "person_lookup_ssn": "ssn", "person_lookup_name": "name", "person_lookup_first_name": "first", "person_lookup_middle_name": "middle", "person_lookup_last_name": "last" } },
                      { "id": "group", "type": "RepeatingGroup", "textResourceBindings": { "add_button_full": "addFull", "add_button": "add", "save_button": "save", "save_and_next_button": "next", "edit_button_close": "close", "edit_button_open": "open", "pagination_next_button": "pageNext", "pagination_back_button": "pageBack", "multipage_next_button": "multiNext", "multipage_back_button": "multiBack", "title": "title" } },
                      { "id": "text", "type": "Text", "add_button": "same", "textResourceBindings": { "add_button": "same" } },
                      { "id": "escaped", "type": "RepeatingGroup", "textResourceBindings": { "add_button": "add" } }
                    ]
                  }
                }
                """
            );

        var run = await UpgradeRun.Of(app, new BindingNames());

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  { "id": "person", "type": "PersonLookup", "dataModelBindings": { "ssn": "ssn", "fullName": "name", "firstName": "first", "middleName": "middle", "lastName": "last" } },
                  { "id": "group", "type": "RepeatingGroup", "textResourceBindings": { "addButtonFull": "addFull", "addButton": "add", "saveButton": "save", "saveAndNextButton": "next", "editButtonClose": "close", "editButtonOpen": "open", "paginationNextButton": "pageNext", "paginationBackButton": "pageBack", "multipageNextButton": "multiNext", "multipageBackButton": "multiBack", "title": "title" } },
                  { "id": "text", "type": "Text", "add_button": "same", "textResourceBindings": { "add_button": "same" } },
                  { "id": "escaped", "type": "RepeatingGroup", "textResourceBindings": { "addButton": "add" } }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        var step = run.Step("layouts.bindingNames");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(16, step.Findings.Count);
        Assert.All(step.Findings, finding => Assert.Equal("layouts.bindingName", finding.Code));
        Assert.Equal(new Evidence(AppPath.Parse(Page), 5, "group"), step.Findings[5].Evidence[0]);
    }

    [Fact]
    public async Task AComponentWithABindingUnderBothNamesIsLeftToAPerson()
    {
        const string page =
            """{"data":{"layout":[{"id":"g","type":"RepeatingGroup","textResourceBindings":{"add_button":"a","addButton":"b","save_button":"c"}}]}}""";
        var app = TestApp.Empty().WithFile(Page, page);

        var run = await UpgradeRun.Of(app, new BindingNames());

        Assert.Equal(page, run.Text(Page));
        var step = run.Step("layouts.bindingNames");
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("layouts.bindingConflict", finding.Code);
        Assert.Contains("add_button, addButton", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEscapedBindingNameIsRenamedWithoutCorruptingThePage()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """{"data":{"layout":[{"id":"group","type":"RepeatingGroup","textResourceBindings":{"\u0061dd_button":"add"}}]}}"""
            );

        var run = await UpgradeRun.Of(app, new BindingNames());

        Assert.Equal(
            """{"data":{"layout":[{"id":"group","type":"RepeatingGroup","textResourceBindings":{"addButton":"add"}}]}}""",
            run.Text(Page)
        );
        var finding = Assert.Single(run.Step("layouts.bindingNames").Findings);
        Assert.Equal("layouts.bindingName", finding.Code);
    }

    [Fact]
    public async Task AConvertedQueryParameterNamedTypeIsLeftUntouched()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """{"data":{"layout":[{"id":"options","type":"Dropdown","mapping":{"Model.Kind":"type"}}]}}"""
            );

        var run = await UpgradeRun.Of(app, new DeprecatedLayoutProperties(), new BindingNames());

        Assert.Equal(
            """{"data":{"layout":[{"id":"options","type":"Dropdown","queryParameters":{"type": ["dataModel", "Model.Kind"]}}]}}""",
            run.Text(Page)
        );
        Assert.Empty(run.Step("layouts.bindingNames").Findings);
    }
}
