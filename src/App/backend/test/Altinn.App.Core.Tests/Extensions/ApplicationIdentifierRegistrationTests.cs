using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.ExternalApi;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Tests.Internal.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Altinn.App.Core.Tests.Extensions;

public sealed class ApplicationIdentifierRegistrationTests : IDisposable
{
    private readonly DirectoryInfo _appDir = Directory.CreateTempSubdirectory("AppIdentifier-");

    public void Dispose() => _appDir.Delete(recursive: true);

    /// <summary>
    /// An external api client that needs the app's identity, as one that builds urls from it would.
    /// </summary>
    private sealed class ClientWithAppIdentifier(AppIdentifier appIdentifier) : IExternalApiClient
    {
        public string Id => $"client-of-{appIdentifier.App}";

        public Task<object?> GetExternalApiData(
            InstanceIdentifier instanceIdentifier,
            Dictionary<string, string> queryParams
        ) => Task.FromResult<object?>(null);
    }

    [Fact]
    public async Task The_identifier_comes_from_the_file_so_a_client_that_injects_it_does_not_recurse()
    {
        TestAppFiles.WriteMinimalApplicationMetadata(_appDir.FullName);
        var services = new ServiceCollection();
        services.AddSingleton(TestAppFiles.Load(_appDir.FullName));
        services.AddSingleton<IFrontendFeatures>(new FrontendFeatures(new ConfigurationBuilder().Build()));
        services.AddSingleton<IAppFiles, AppFilesService>();
        services.AddAppImplementationFactory();
        services.AddTransient<IExternalApiFactory, ExternalApiFactory>();
        services.AddTransient<IExternalApiClient, ClientWithAppIdentifier>();
        Core.Extensions.ServiceCollectionExtensions.AddApplicationIdentifier(services);
        await using var provider = services.BuildServiceProvider();

        // Starting the app files service reads the external API ids, which constructs the client, which resolves the
        // identifier, which must not come back through the metadata
        var env = new Mock<IHostEnvironment>();
        env.SetupGet(e => e.EnvironmentName).Returns("Production");
        env.SetupGet(e => e.ContentRootPath).Returns(_appDir.FullName);
        var appFilesService = new AppFilesHostedService(
            provider.GetRequiredService<AppFilesAccessor>(),
            env.Object,
            NullLogger<AppFilesHostedService>.Instance,
            frontendFeatures: provider.GetRequiredService<IFrontendFeatures>(),
            externalApiFactory: provider.GetRequiredService<IExternalApiFactory>()
        );
        await appFilesService.StartAsync(CancellationToken.None);
        await appFilesService.StopAsync(CancellationToken.None);
        var metadata = provider.GetRequiredService<IAppFiles>().ApplicationMetadata;

        Assert.Equal("app", provider.GetRequiredService<AppIdentifier>().App);
        Assert.Equal<string>(["client-of-app"], metadata.ExternalApiIds);
    }
}
