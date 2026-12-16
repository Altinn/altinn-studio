using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ComponentFormPropertiesTests
{
    private const string Page = "App/ui/form/layouts/Start.json";
    private const string Id = "layouts.formProperties";

    private static Task<UpgradeRun> Upgrade(params string[] components) =>
        UpgradeRun.Of(
            TestApp.Empty().WithFile(Page, """{"data":{"layout":[""" + string.Join(",", components) + "]}}"),
            new ComponentFormProperties()
        );

    [Theory]
    [InlineData("""{"id":"a","type":"Group","required":false}""", """{"id":"a","type":"Group"}""")]
    [InlineData("""{"id":"a","type":"Accordion","required":true}""", """{"id":"a","type":"Accordion"}""")]
    [InlineData("""{"id":"a","type":"Heading","required":null}""", """{"id":"a","type":"Heading"}""")]
    [InlineData("""{"id":"a","type":"FileUpload","required":false}""", """{"id":"a","type":"FileUpload"}""")]
    [InlineData(
        """{"id":"a","type":"FileUploadWithTag","required":false,"minNumberOfAttachments":0}""",
        """{"id":"a","type":"FileUploadWithTag","minNumberOfAttachments":0}"""
    )]
    [InlineData(
        """{"id":"a","type":"FileUpload","required":true,"minNumberOfAttachments":2}""",
        """{"id":"a","type":"FileUpload","minNumberOfAttachments":2}"""
    )]
    [InlineData("""{"id":"a","type":"FileUpload","required":1}""", """{"id":"a","type":"FileUpload"}""")]
    [InlineData(
        """{"id":"a","type":"RepeatingGroup","children":[],"required":false,"minCount":0}""",
        """{"id":"a","type":"RepeatingGroup","children":[],"minCount":0}"""
    )]
    [InlineData("""{"id":"a","type":"Subform","required":7}""", """{"id":"a","type":"Subform"}""")]
    [InlineData(
        """{"id":"a","type":"AddToList","required":true,"readOnly":true}""",
        """{"id":"a","type":"AddToList"}"""
    )]
    [InlineData(
        """{"id":"a","type":"List","required":true,"readOnly":false}""",
        """{"id":"a","type":"List","required":true}"""
    )]
    [InlineData(
        """{"id":"a","type":"SimpleTable","required":true,"readOnly":["equals",1,1]}""",
        """{"id":"a","type":"SimpleTable"}"""
    )]
    [InlineData("""{"id":"a","type":"Subform","readOnly":["equals",1,1]}""", """{"id":"a","type":"Subform"}""")]
    [InlineData("""{"id":"a","type":"Subform","readOnly":null}""", """{"id":"a","type":"Subform"}""")]
    public async Task WhatV9DoesNotTakeIsRemoved(string before, string after)
    {
        var run = await Upgrade(before);

        Assert.Equal("""{"data":{"layout":[""" + after + "]}}", run.Text(Page));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Changed, "layouts.formProperties"), (finding.Kind, finding.Code));
        Assert.Equal(new Evidence(AppPath.Parse(Page), 1, "a"), finding.Evidence[0]);
    }

    [Theory]
    [InlineData("FileUpload", "minNumberOfAttachments", "false", "2")]
    [InlineData("FileUpload", "minNumberOfAttachments", "true", "0")]
    [InlineData("FileUploadWithTag", "minNumberOfAttachments", "false", "1")]
    [InlineData("FileUploadWithTag", "minNumberOfAttachments", "true", "0")]
    [InlineData("RepeatingGroup", "minCount", "false", "2")]
    [InlineData("RepeatingGroup", "minCount", "true", "0")]
    [InlineData("FileUpload", "minNumberOfAttachments", "true", """["dataModel","minimum"]""")]
    [InlineData("FileUpload", "minNumberOfAttachments", "true", "\"two\"")]
    [InlineData("RepeatingGroup", "minCount", """["equals",1,1]""", "1")]
    [InlineData("Subform", "minCount", "true", "1")]
    [InlineData("Subform", "minCount", "false", "0")]
    public async Task RequiredThatDoesNotSayWhatTheCountSaysIsLeftToAPerson(
        string type,
        string count,
        string required,
        string minimum
    )
    {
        var component =
            $$"""{"id":"item","type":"{{type}}","children":[],"required":{{required}},"{{count}}":{{minimum}}}""";

        var run = await Upgrade(component);

        Assert.Equal("""{"data":{"layout":[""" + component + "]}}", run.Text(Page));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal((FindingKind.Manual, "layouts.minimum"), (finding.Kind, finding.Code));
        Assert.Contains($"{type} 'item' in {Page}", finding.Message, StringComparison.Ordinal);
        Assert.Contains(
            type == "Subform" ? "applicationmetadata.json" : count,
            finding.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task RequiredIsKeptWhenTheMinimumConflictsAndReadOnlyRemovedBeside()
    {
        var run = await Upgrade("""{"id":"s","type":"Subform","required":true,"readOnly":true}""");

        Assert.Equal("""{"data":{"layout":[{"id":"s","type":"Subform","required":true}]}}""", run.Text(Page));
        Assert.Equal(
            ["layouts.minimum", "layouts.formProperties"],
            run.Step(Id).Findings.Select(finding => finding.Code)
        );
    }

    [Theory]
    [InlineData("""{"id":"a","type":"Input","required":true,"readOnly":true}""")]
    [InlineData("""{"id":"a","type":"FileUpload","readOnly":true}""")]
    [InlineData("""{"id":"a","type":"FileUploadWithTag","readOnly":true}""")]
    [InlineData("""{"id":"a","type":"ExtensionComponent","required":true,"readOnly":true}""")]
    [InlineData("""{"id":"a","type":"Paragraph","required":true,"required":false}""")]
    [InlineData("""{"id":"a","type":"FileUpload","minNumberOfAttachments":2}""")]
    public async Task AComponentThatTakesThemOrHasNoneOrCannotBeReadIsLeft(string component)
    {
        var run = await Upgrade(component);

        Assert.Equal("""{"data":{"layout":[""" + component + "]}}", run.Text(Page));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("""{"id":"upload","type":"FileUpload","required":true}""", "minNumberOfAttachments")]
    [InlineData("""{"id":"group","type":"RepeatingGroup","children":[],"required":true}""", "minCount")]
    public async Task RequiredTrueWithImplicitZeroMinimumIsKeptAsManual(string component, string minimum)
    {
        var run = await Upgrade(component);

        Assert.Equal("""{"data":{"layout":[""" + component + "]}}", run.Text(Page));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal((FindingKind.Manual, "layouts.minimum"), (finding.Kind, finding.Code));
        Assert.Contains(minimum, finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task InvalidIdIsReportedByTheCheckWhileValidSiblingConflictStillReports(string id)
    {
        var page = $$"""
            { "data": { "layout": [
              { "id": {{id}}, "type": "FileUpload", "required": false, "minNumberOfAttachments": 2 },
              { "id": "group", "type": "RepeatingGroup", "children": [], "required": false, "minCount": 1 }
            ] } }
            """;

        var run = await UpgradeRun.Of(
            TestApp.Empty().WithFile(Page, page),
            new LayoutComponents(),
            new ComponentFormProperties()
        );

        Assert.Equal(page, run.Text(Page));
        Assert.Single(run.Step("layouts.components").Findings);
        var conflict = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("layouts.minimum", "group"), (conflict.Code, conflict.Evidence[0].Symbol));
    }

    [Fact]
    public async Task CommentsArePreservedWhileRemovingRequired()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                { "data": { "layout": [
                  // Keep this explanation.
                  { "id": "attachment", "type": "FileUpload", "required": false }
                ] } }
                """
            );

        var run = await UpgradeRun.Of(app, new ComponentFormProperties());

        Assert.Equal(
            """
            { "data": { "layout": [
              // Keep this explanation.
              { "id": "attachment", "type": "FileUpload" }
            ] } }
            """,
            run.Text(Page)
        );
    }
}
