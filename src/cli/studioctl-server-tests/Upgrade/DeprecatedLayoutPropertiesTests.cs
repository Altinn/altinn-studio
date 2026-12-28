using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.TestPage;

namespace Studioctl.Tests.Upgrade;

public sealed class DeprecatedLayoutPropertiesTests
{
    private const string Id = "layouts.deprecatedProperties";

    private static Task<UpgradeRun> Upgrade(params string[] components) =>
        UpgradeRun.Of(WithComponents(components), new DeprecatedLayoutProperties());

    private static string Layout(params string[] components) =>
        """{"data":{"layout":[""" + string.Join(",", components) + "]}}";

    [Theory]
    [InlineData(
        """{"id":"a","type":"Dropdown","optionsId":"colors","mapping":{"Animals.IsForeign":"foreign"}}""",
        """{"id":"a","type":"Dropdown","optionsId":"colors","queryParameters":{"foreign": ["dataModel", "Animals.IsForeign"]}}"""
    )]
    [InlineData(
        """{"id":"a","type":"FileUpload","optionsId":"tags","mapping":{"A":"a"}}""",
        """{"id":"a","type":"FileUpload","optionsId":"tags","queryParameters":{"a": ["dataModel", "A"]}}"""
    )]
    [InlineData(
        """{"id":"a","type":"FileUploadWithTag","mapping":{"A":"a"}}""",
        """{"id":"a","type":"FileUploadWithTag","queryParameters":{"a": ["dataModel", "A"]}}"""
    )]
    [InlineData(
        """{"id":"a","type":"RadioButtons","mapping":{"Group[{0}].Nested[{1}].source":"source"}}""",
        """{"id":"a","type":"RadioButtons","queryParameters":{"source": ["dataModel", "Group.Nested.source"]}}"""
    )]
    [InlineData(
        """{"id":"a","type":"Checkboxes","mapping":{"Animals.IsForeign":"foreign"},"queryParameters":{"region":"asia"}}""",
        """{"id":"a","type":"Checkboxes","queryParameters":{"region":"asia","foreign":["dataModel", "Animals.IsForeign"]}}"""
    )]
    [InlineData(
        """{"id":"a","type":"InstantiationButton","mapping":{"Skjema.Name":"name"}}""",
        """{"id":"a","type":"InstantiationButton","queryParameters":{"name": ["dataModel", "Skjema.Name"]}}"""
    )]
    [InlineData(
        """{"id":"a","type":"PaymentDetails","mapping":{"Skjema.Amount":"amount"}}""",
        """{"id":"a","type":"PaymentDetails","refetchDependencies":{"amount": ["dataModel", "Skjema.Amount"]}}"""
    )]
    [InlineData(
        """{"id":"a","type":"Button","mode":"instantiate","mapping":{"Skjema.Name":"name"}}""",
        """{"id":"a","type":"InstantiationButton","queryParameters":{"name": ["dataModel", "Skjema.Name"]}}"""
    )]
    [InlineData("""{"id":"a","type":"Button","mode":"instantiate"}""", """{"id":"a","type":"InstantiationButton"}""")]
    [InlineData(
        """{"id":"a","type":"Button","mode":"save","mapping":{"Name":"name"}}""",
        """{"id":"a","type":"Button"}"""
    )]
    [InlineData(
        """{"id":"a","type":"Button","mode":"submit","mapping":{"Name":"name"}}""",
        """{"id":"a","type":"Button"}"""
    )]
    [InlineData("""{"id":"a","type":"Button","mode":"save"}""", """{"id":"a","type":"Button"}""")]
    [InlineData("""{"id":"a","type":"Button","mode":"submit"}""", """{"id":"a","type":"Button"}""")]
    [InlineData("""{"id":"a","type":"List","mapping":{}}""", """{"id":"a","type":"List"}""")]
    public async Task WhatV8MappedAndWhatAButtonDidIsWrittenInV9sWay(string before, string after)
    {
        var run = await Upgrade(before);

        Assert.Equal(Layout(after), run.Text(Page));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Changed, "layouts.removedProperties"), (finding.Kind, finding.Code));
        Assert.Equal(new Evidence(AppPath.Parse(Page), 1, "a"), finding.Evidence[0]);
    }

    [Theory]
    [InlineData(
        """{"id":"a","type":"List","dataModelBindings":{"name":"Person.Name","age":"Person.Age"},"bindingToShowInSummary":"Person.Age"}""",
        """{"id":"a","type":"List","dataModelBindings":{"name":"Person.Name","age":"Person.Age"},"summaryBinding":"age"}"""
    )]
    [InlineData(
        """{"id":"a","type":"List","dataModelBindings":{"name":{"dataType":"model","field":"Person.Name"}},"bindingToShowInSummary":"Person.Name"}""",
        """{"id":"a","type":"List","dataModelBindings":{"name":{"dataType":"model","field":"Person.Name"}},"summaryBinding":"name"}"""
    )]
    [InlineData(
        """{"id":"a","type":"List","summaryBinding":"name","bindingToShowInSummary":"Person.Name"}""",
        """{"id":"a","type":"List","summaryBinding":"name"}"""
    )]
    [InlineData(
        """{"id":"a","type":"List","dataModelBindings":{"name":"N"},"bindingToShowInSummary":"N","mapping":{"Q":"q"}}""",
        """{"id":"a","type":"List","dataModelBindings":{"name":"N"},"queryParameters":{"q": ["dataModel", "Q"]},"summaryBinding":"name"}"""
    )]
    public async Task TheFieldAListShowsInItsSummaryIsNamedByItsBinding(string before, string after)
    {
        var run = await Upgrade(before);

        Assert.Equal(Layout(after), run.Text(Page));
        Assert.Equal("layouts.removedProperties", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData("AddToList", false, false, false)]
    [InlineData("ButtonGroup", false, false, false)]
    [InlineData("Date", false, true, true)]
    [InlineData("Heading", false, false, false)]
    [InlineData("Header", false, false, false)]
    [InlineData("ImageUpload", false, true, true)]
    [InlineData("Number", false, true, true)]
    [InlineData("Option", false, true, true)]
    [InlineData("OrganizationLookup", false, true, true)]
    [InlineData("Paragraph", false, false, false)]
    [InlineData("PersonLookup", false, true, true)]
    [InlineData("SimpleTable", false, true, true)]
    [InlineData("Text", false, true, true)]
    [InlineData("Payment", true, false, true)]
    [InlineData("Input", true, true, true)]
    [InlineData("UnknownComponent", true, true, true)]
    public async Task SummaryPropertiesAreRemovedFromTheTypesV9DoesNotTakeThemOn(
        string type,
        bool keepsRenderAsSummary,
        bool keepsForceShowInSummary,
        bool keepsTitles
    )
    {
        var run = await Upgrade(
            $$$"""{"id":"a","type":"{{{type}}}","renderAsSummary":false,"forceShowInSummary":["equals",1,1],"textResourceBindings":{"title":"t","summaryTitle":"s","summaryAccessibleTitle":"sa"}}"""
        );

        var text = run.Text(Page);
        Assert.Equal(keepsRenderAsSummary, text.Contains("renderAsSummary", StringComparison.Ordinal));
        Assert.Equal(keepsForceShowInSummary, text.Contains("forceShowInSummary", StringComparison.Ordinal));
        Assert.Equal(keepsTitles, text.Contains("summaryTitle", StringComparison.Ordinal));
        Assert.Equal(keepsTitles, text.Contains("summaryAccessibleTitle", StringComparison.Ordinal));
        Assert.Contains("\"title\":\"t\"", text, StringComparison.Ordinal);
        Assert.Equal(
            keepsRenderAsSummary && keepsForceShowInSummary && keepsTitles ? 0 : 1,
            run.Step(Id).Findings.Count
        );
    }

    [Theory]
    [InlineData(
        """{"id":"a","type":"AddToList","textResourceBindings":{"summaryTitle":null,"summaryAccessibleTitle":"s"}}""",
        """{"id":"a","type":"AddToList"}"""
    )]
    [InlineData(
        """{"id":"a","type":"ButtonGroup","textResourceBindings":{"summaryTitle":null,"summaryAccessibleTitle":"s"}}""",
        """{"id":"a","type":"ButtonGroup"}"""
    )]
    [InlineData(
        """{"id":"a","type":"Heading","textResourceBindings":{"summaryTitle":null,"summaryAccessibleTitle":"s"}}""",
        """{"id":"a","type":"Heading"}"""
    )]
    [InlineData(
        """{"id":"a","type":"Paragraph","textResourceBindings":{"summaryTitle":null,"summaryAccessibleTitle":"s"}}""",
        """{"id":"a","type":"Paragraph"}"""
    )]
    [InlineData(
        """{"id":"a","type":"Divider","textResourceBindings":{"title":"t"}}""",
        """{"id":"a","type":"Divider"}"""
    )]
    public async Task TextResourceBindingsWithNothingLeftAreRemoved(string before, string after)
    {
        var run = await Upgrade(before);

        Assert.Equal(Layout(after), run.Text(Page));
    }

    [Theory]
    [InlineData(
        """{"id":"a","type":"Checkboxes","mapping":{"Animals.IsForeign":"foreign"},"queryParameters":{"foreign":"true"}}""",
        "queryParameters"
    )]
    [InlineData(
        """{"id":"a","type":"PaymentDetails","mapping":{"Animals.IsForeign":"foreign"},"refetchDependencies":{"foreign":"true"}}""",
        "refetchDependencies"
    )]
    [InlineData("""{"id":"a","type":"Dropdown","mapping":{"A":"x","B":"x"}}""", "more than one field")]
    [InlineData("""{"id":"a","type":"Dropdown","mapping":{"A":"a","B":7}}""", "'B'")]
    [InlineData(
        """{"id":"a","type":"List","dataModelBindings":{"name":"Person.Name"},"bindingToShowInSummary":"Person.Age"}""",
        "Person.Age"
    )]
    public async Task WhatCannotBeWrittenInV9sWayWithoutAChoiceIsLeftToAPerson(string component, string mentioned)
    {
        var run = await Upgrade(component);

        Assert.Equal(Layout(component), run.Text(Page));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Manual, "layouts.deprecatedProperty"), (finding.Kind, finding.Code));
        Assert.Contains("'a'", finding.Message, StringComparison.Ordinal);
        Assert.Contains(mentioned, finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input","mapping":{"A":"a"},"mode":"x"}""")]
    [InlineData("""{"id":"a","type":"Button","mode":7}""")]
    [InlineData("""{"id":"a","type":"Dropdown","mapping":{"A":"a","A":"b"}}""")]
    [InlineData("""{"id":"a","type":"Dropdown","optionsId":"x","queryParameters":{"q":"1"}}""")]
    public async Task AComponentWithNothingV9RemovedOrThatCannotBeReadIsLeft(string component)
    {
        var run = await Upgrade(component);

        Assert.Equal(Layout(component), run.Text(Page));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task PreservesCommentsSchemaUrlNorwegianCharactersAndLeavesSettingsJsonUntouched()
    {
        const string settings = """{"data":{"layout":[{"id":"c","type":"Dropdown","mapping":{"A":"a"}}]}}""";
        var app = WithPage(
                """
                {
                  "$schema": "https://altinncdn.no/toolkits/altinn-app-frontend/4/schemas/json/layout/layout.schema.v1.json",
                  "data": {
                    "layout": [
                      {
                        // The colours on offer depend on where the animal is from
                        "id": "colors",
                        "type": "Dropdown",
                        "optionsId": "colors",
                        "textResourceBindings": { "title": "Velg farge på dyret" },
                        "dataModelBindings": { "simpleBinding": "Dyr.Farge_æøå" },
                        "formatting": { "number": { "format": "+47 ### ## ###" } },
                        "mapping": { "Animals.IsForeign": "foreign" }
                      },
                      {
                        // Payment refetch
                        "id": "pay",
                        "type": "PaymentDetails",
                        "mapping": { "Order.Total": "total" }
                      }
                    ]
                  }
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", settings);

        var run = await UpgradeRun.Of(app, new DeprecatedLayoutProperties());

        var after = run.Text(Page);
        Assert.Contains("// The colours on offer depend on where the animal is from", after, StringComparison.Ordinal);
        Assert.Contains("// Payment refetch", after, StringComparison.Ordinal);
        Assert.Contains("Velg farge på dyret", after, StringComparison.Ordinal);
        Assert.Contains("Dyr.Farge_æøå", after, StringComparison.Ordinal);
        Assert.Contains("+47 ### ## ###", after, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u", after, StringComparison.Ordinal);
        Assert.Contains("queryParameters", after, StringComparison.Ordinal);
        Assert.Contains("refetchDependencies", after, StringComparison.Ordinal);
        Assert.Equal(settings, run.Text("App/ui/form/Settings.json"));
    }

    [Fact]
    public async Task AMappingOnLinesOfItsOwnBecomesQueryParametersOnLinesOfTheirOwn()
    {
        var run = await UpgradeRun.Of(
            TestApp
                .Empty()
                .WithFile(
                    Page,
                    "{\n  \"data\": {\n    \"layout\": [\n      {\n        \"id\": \"a\",\n        \"type\": \"Dropdown\",\n        \"optionsId\": \"colors\",\n        \"mapping\": {\n          \"Animals.IsForeign\": \"foreign\"\n        }\n      }\n    ]\n  }\n}\n"
                ),
            new DeprecatedLayoutProperties()
        );

        Assert.Equal(
            "{\n  \"data\": {\n    \"layout\": [\n      {\n        \"id\": \"a\",\n        \"type\": \"Dropdown\",\n        \"optionsId\": \"colors\",\n        \"queryParameters\": {\n          \"foreign\": [\n            \"dataModel\",\n            \"Animals.IsForeign\"\n          ]\n        }\n      }\n    ]\n  }\n}\n",
            run.Text(Page)
        );
    }
}
