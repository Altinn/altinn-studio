using Altinn.Codelists.Posten;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.Codelists.Tests.Posten.Clients;

public class PostalCodesHttpClientTests
{
    [Fact]
    public async Task Get()
    {
        var services = new ServiceCollection();
        services.AddPostenClient();
        services.AnswerWithRecordedRegister();
        await using var serviceProvider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );

        var client = serviceProvider.GetRequiredService<IPostalCodesClient>();

        var postalCodes = await client.GetPostalCodes();

        await Verify(postalCodes);
    }
}
