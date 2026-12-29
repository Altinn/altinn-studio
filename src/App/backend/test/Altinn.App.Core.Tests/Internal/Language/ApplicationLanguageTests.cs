using Altinn.App.Core.Internal.Language;

namespace Altinn.App.Core.Tests.Internal.Language;

public sealed class ApplicationLanguageTests
{
    [Fact]
    public async Task Languages_come_from_the_text_resource_files()
    {
        var appFiles = TestApp
            .Files(
                ("config/texts/resource.es.json", """{ "language": "es", "resources": [] }"""),
                ("config/texts/resource.en.json", """{ "language": "en", "resources": [] }"""),
                ("config/texts/resource.en-GB.json", """{ "language": "en-GB", "resources": [] }"""),
                ("config/texts/notes.json", """{ "language": "ignored" }""")
            )
            .Accessor();

        var languages = await new ApplicationLanguage(appFiles).GetApplicationLanguages();

        Assert.Equal(["en", "es"], languages.Select(l => l.Language));
    }

    [Fact]
    public async Task No_text_resources_gives_no_languages()
    {
        var appFiles = TestApp.Files().Accessor();

        Assert.Empty(await new ApplicationLanguage(appFiles).GetApplicationLanguages());
    }
}
