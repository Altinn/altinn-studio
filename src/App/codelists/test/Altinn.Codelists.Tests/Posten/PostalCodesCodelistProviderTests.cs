using Altinn.App.Core.Features;
using Altinn.Codelists.Posten;
using Altinn.Codelists.Tests.Posten.Clients;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.Codelists.Tests.Posten;

public class PostalCodesCodelistProviderTests
{
    [Fact]
    public async Task Get()
    {
        var services = new ServiceCollection();
        services.AddPosten();
        services.AnswerWithRecordedRegister();
        await using var serviceProvider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );

        var client = serviceProvider.GetRequiredService<IPostalCodesClient>();
        var optionsProvider = serviceProvider.GetRequiredService<IAppOptionsProvider>();

        var postalCodes = await client.GetPostalCodes();
        var options = await optionsProvider.GetAppOptions(null, []);

        var clientCodes = postalCodes.Select(p => p.PostCode).ToHashSet();
        Assert.NotNull(options.Options);
        var optionsCodes = options
            .Options.Select(o =>
            {
                Assert.NotNull(o.Value);
                return o.Value;
            })
            .ToHashSet();

        Assert.True(clientCodes.SetEquals(optionsCodes));
    }
}
