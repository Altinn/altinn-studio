using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class OrganizationLookupsTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    // The old spellings are what real v8 pages have. A spelling pass once made them the new ones, and the migration
    // then changed nothing while every test passed.
    [Fact]
    public async Task AnOrganisationLookupGetsTheTypeAndTheBindingNamesThatV9Knows()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {
                  "data": {
                    "layout": [
                      {
                        "id": "org",
                        "type": "OrganisationLookup",
                        "dataModelBindings": {
                          "organisation_lookup_orgnr": "Model.OrgNr",
                          "organisation_lookup_name": "Model.OrgName"
                        }
                      },
                      { "id": "early", "type": "OrganizationLookup", "dataModelBindings": { "organization_lookup_orgnr": "Model.Nr" } },
                      { "id": "done", "type": "OrganizationLookup", "dataModelBindings": { "orgnr": "Model.Nr", "name": "Model.Name" } },
                      { "id": "body", "type": "Paragraph", "dataModelBindings": { "organisation_lookup_orgnr": "x" } }
                    ]
                  }
                }
                """
            );

        var run = await UpgradeRun.Of(app, new OrganizationLookups());

        Assert.Equal(
            """
            {
              "data": {
                "layout": [
                  {
                    "id": "org",
                    "type": "OrganizationLookup",
                    "dataModelBindings": {
                      "orgnr": "Model.OrgNr",
                      "name": "Model.OrgName"
                    }
                  },
                  { "id": "early", "type": "OrganizationLookup", "dataModelBindings": { "orgnr": "Model.Nr" } },
                  { "id": "done", "type": "OrganizationLookup", "dataModelBindings": { "orgnr": "Model.Nr", "name": "Model.Name" } },
                  { "id": "body", "type": "Paragraph", "dataModelBindings": { "organisation_lookup_orgnr": "x" } }
                ]
              }
            }
            """,
            run.Text(Page)
        );
        var step = run.Step("layouts.organizationLookups");
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(
            [
                "layouts.organizationLookupType org",
                "layouts.bindingName org",
                "layouts.bindingName org",
                "layouts.bindingName early",
            ],
            step.Findings.Select(finding => $"{finding.Code} {finding.Evidence[0].Symbol}")
        );
        Assert.Equal(new Evidence(AppPath.Parse(Page), 4, "org"), step.Findings[0].Evidence[0]);
    }

    [Fact]
    public async Task ALookupWithABindingUnderTwoNamesIsLeftToAPerson()
    {
        const string page = """
            {"data":{"layout":[{"id":"org","type":"OrganisationLookup","dataModelBindings":{
              "organisation_lookup_orgnr":"A","orgnr":"B","organisation_lookup_name":"C"}}]}}
            """;
        var app = TestApp.Empty().WithFile(Page, page);

        var run = await UpgradeRun.Of(app, new OrganizationLookups());

        Assert.Equal(page, run.Text(Page));
        var step = run.Step("layouts.organizationLookups");
        Assert.Equal(StepStatus.Manual, step.Status);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("layouts.bindingConflict", finding.Code);
        Assert.Contains("organisation_lookup_orgnr, orgnr", finding.Message, StringComparison.Ordinal);
    }
}
