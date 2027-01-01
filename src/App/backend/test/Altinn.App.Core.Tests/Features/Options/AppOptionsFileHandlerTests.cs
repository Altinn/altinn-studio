using Altinn.App.Core.Features.Options;

namespace Altinn.App.Core.Tests.Features.Options;

public sealed class AppOptionsFileHandlerTests
{
    private static AppOptionsFileHandler CreateHandler(TestApp app) => new(app.Accessor());

    [Fact]
    public async Task Reads_the_option_list_from_the_app_files()
    {
        var handler = CreateHandler(
            TestApp.Files(
                (
                    "options/land.json",
                    """
                    [
                        // comments and trailing commas are accepted
                        { "value": "NO", "label": "Norge", "description": "Landet", "helpText": "Hjelp" },
                        { "value": "SE", "label": "Sverige" },
                    ]
                    """
                )
            )
        );

        var options = await handler.ReadOptionsFromFile("land");

        Assert.NotNull(options);
        Assert.Collection(
            options,
            option =>
            {
                Assert.Equal("NO", option.Value);
                Assert.Equal("Norge", option.Label);
                Assert.Equal("Landet", option.Description);
                Assert.Equal("Hjelp", option.HelpText);
            },
            option =>
            {
                Assert.Equal("SE", option.Value);
                Assert.Equal("Sverige", option.Label);
            }
        );
    }

    [Fact]
    public async Task Returns_null_when_the_option_list_does_not_exist()
    {
        var handler = CreateHandler(TestApp.Files());

        Assert.Null(await handler.ReadOptionsFromFile("missing"));
    }

    [Fact]
    public async Task Option_ids_are_looked_up_by_name_and_cannot_leave_the_options_folder()
    {
        var handler = CreateHandler(TestApp.Files(("options/land.json", "[]")));

        Assert.Null(await handler.ReadOptionsFromFile("../options/land"));
        Assert.Null(await handler.ReadOptionsFromFile("../config/applicationmetadata"));
    }
}
