using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Features.Options.Altinn3LibraryCodeList;
using Altinn.App.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Altinn.App.Core.Tests.Features.Options;

public class AppOptionsServiceTests
{
    [Fact]
    public async Task ReferenceToACodeListInTheLibrary_GivesTheOptionsInTheLibrary()
    {
        var expected = new AppOptions { Options = [new AppOption { Value = "0301", Label = "Oslo" }] };
        var library = new Mock<IAltinn3LibraryCodeListService>(MockBehavior.Strict);
        library
            .Setup(service =>
                service.GetAppOptions("digdir", "kommuner", "latest", "nb", It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(expected);
        var services = new ServiceCollection();
        services.AddAppImplementationFactory();
        services.AddSingleton(Mock.Of<IAppOptionsFileHandler>());
        services.AddSingleton<AppOptionsFactory>();
        services.AddSingleton<InstanceAppOptionsFactory>();
        services.AddSingleton(library.Object);
        services.AddSingleton<AppOptionsService>();
        await using var provider = services.BuildStrictServiceProvider();

        AppOptions options = await provider
            .GetRequiredService<AppOptionsService>()
            .GetOptions("lib**digdir**kommuner**latest", "nb", []);

        Assert.Same(expected, options);
    }
}
