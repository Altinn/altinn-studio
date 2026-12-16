using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.Frontend3To4;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class ComponentPropertiesTests
{
    private const string Page = "App/ui/form/layouts/Start.json";

    [Fact]
    public async Task RemovesOnlyObsoletePropertiesForEachComponentType()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Page,
                """
                {"data":{"layout":[
                  {"id":"a","type":"Paragraph","componentType":"x","textResourceId":"x","customType":"x","description":"x","pageRef":"x","size":"S","required":false,"readOnly":true,"dataModelBindings":{}},
                  {"id":"b","type":"Panel","size":"S","triggers":[]},
                  {"id":"c","type":"NavigationBar","textResourceBindings":{}},
                  {"id":"d","type":"RepeatingGroup","required":true,"dataModelBindings":{"group":"rows"}},
                  {"id":"e","type":"FileUpload","dataModelBindings":{}},
                  {"id":"f","type":"FileUploadWithTag","dataModelBindings":{"simpleBinding":"file"}},
                  {"id":"g","type":"Grid","dataModelBindings":{},"required":true,"readOnly":false,"size":"S"}
                ]}}
                """
            );
        var run = await UpgradeRun.Of(app, new ComponentProperties());
        Assert.Equal(
            """
            {"data":{"layout":[
              {"id":"a","type":"Paragraph"},
              {"id":"b","type":"Panel"},
              {"id":"c","type":"NavigationBar"},
              {"id":"d","type":"RepeatingGroup","dataModelBindings":{"group":"rows"}},
              {"id":"e","type":"FileUpload"},
              {"id":"f","type":"FileUploadWithTag","dataModelBindings":{"simpleBinding":"file"}},
              {"id":"g","type":"Grid","dataModelBindings":{},"required":true,"readOnly":false,"size":"S"}
            ]}}
            """,
            run.Text(Page)
        );
        Assert.Equal(14, run.Findings.Count());
    }
}
