using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features.Bootstrap.Models;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Moq;

namespace Altinn.App.Core.Tests.Internal.App;

public sealed class IndexPageGeneratorTests
{
    private static IndexPageGenerator CreateGenerator(TestApp app)
    {
        var appFiles = app.Accessor();
        var frontendFeatures = new Mock<IFrontendFeatures>();
        frontendFeatures.Setup(f => f.GetDictionary()).Returns(new Dictionary<string, bool>());
        return new IndexPageGenerator(frontendFeatures.Object, appFiles);
    }

    [Fact]
    public async Task Custom_assets_and_frontend_assets_are_linked_from_the_app_files()
    {
        var generator = CreateGenerator(
            TestApp.Files(
                (
                    "config/assets.json",
                    """
                    {
                        "stylesheets": [{ "url": "https://cdn.example.com/theme.css" }],
                        "scripts": [{ "url": "https://cdn.example.com/lib.js", "defer": true }]
                    }
                    """
                ),
                ("wwwroot/custom-css/b.css", "body {}"),
                ("wwwroot/custom-css/a.css", "html {}"),
                ("wwwroot/custom-js/x.js", "console.log(1)")
            )
        );

        var globalState = new BootstrapGlobalResponse
        {
            ApplicationMetadata = new ApplicationMetadata("ttd/app"),
            Ui = new UiConfiguration { Folders = [] },
            AvailableLanguages = [],
            PlatformFrontendSettings = TestRuntimeConfiguration.PlatformFrontendSettings(),
        };

        var html = await generator.Generate("ttd", "app", globalState);

        Assert.Contains("href=\"https://cdn.example.com/theme.css\"", html);
        Assert.Contains("<script src=\"https://cdn.example.com/lib.js\" defer></script>", html);
        Assert.Contains("href=\"/ttd/app/custom-css/a.css\"", html);
        Assert.Contains("href=\"/ttd/app/custom-css/b.css\"", html);
        Assert.True(html.IndexOf("a.css", StringComparison.Ordinal) < html.IndexOf("b.css", StringComparison.Ordinal));
        Assert.Contains("<script src=\"/ttd/app/custom-js/x.js\"></script>", html);
        Assert.False(generator.HasLegacyIndexCshtml);
    }

    [Theory]
    [InlineData(true, "\"development\":true")]
    [InlineData(false, "\"development\":false")]
    [InlineData(null, null)]
    public async Task The_development_setting_reaches_the_frontend_only_when_set(
        bool? development,
        string? expectedJson
    )
    {
        var generator = CreateGenerator(TestApp.Files());
        var globalState = new BootstrapGlobalResponse
        {
            ApplicationMetadata = new ApplicationMetadata("ttd/app"),
            Ui = new UiConfiguration { Folders = [] },
            AvailableLanguages = [],
            PlatformFrontendSettings = TestRuntimeConfiguration.Fill(
                new PlatformFrontendSettings { Development = development }
            ),
        };

        var html = await generator.Generate("ttd", "app", globalState);

        if (expectedJson is null)
        {
            // The frontend then decides from the host name.
            Assert.DoesNotContain("\"development\"", html);
        }
        else
        {
            Assert.Contains(expectedJson, html);
        }
    }

    [Fact]
    public void Legacy_index_page_is_detected()
    {
        var generator = CreateGenerator(TestApp.Files(("views/Home/Index.cshtml", "@page")));

        Assert.True(generator.HasLegacyIndexCshtml);
    }
}
