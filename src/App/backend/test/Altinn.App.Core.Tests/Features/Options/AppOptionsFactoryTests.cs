using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Altinn.App.Core.Tests.Features.Options;

public class AppOptionsFactoryTests
{
    private sealed record Fixture(IServiceProvider ServiceProvider) : IDisposable
    {
        public AppOptionsFactory Factory => ServiceProvider.GetRequiredService<AppOptionsFactory>();

        public static Fixture Create(Action<IServiceCollection>? configure = null)
        {
            var services = new ServiceCollection();
            services.AddAppImplementationFactory();
            services.AddSingleton(new Mock<IAppOptionsFileHandler>(MockBehavior.Strict).Object);
            services.AddSingleton<AppOptionsFactory>();
            configure?.Invoke(services);
            var serviceProvider = services.BuildStrictServiceProvider();
            return new(serviceProvider);
        }

        public void Dispose() => (ServiceProvider as IDisposable)?.Dispose();
    }

    [Fact]
    public void GetOptionsProvider_NoCustomOptionsProvider_ShouldReturnDefault()
    {
        using var fixture = Fixture.Create();
        var factory = fixture.Factory;

        IAppOptionsProvider optionsProvider = factory.GetOptionsProvider("country");

        Assert.IsType<DefaultAppOptionsProvider>(optionsProvider);
        Assert.Equal("country", optionsProvider.Id);
    }

    [Fact]
    public void GetOptionsProvider_NoCustomOptionsProvider_ShouldReturnDefaultTwice()
    {
        using var fixture = Fixture.Create();
        var factory = fixture.Factory;

        IAppOptionsProvider optionsProvider1 = factory.GetOptionsProvider("fylke");
        IAppOptionsProvider optionsProvider2 = factory.GetOptionsProvider("kommune");

        Assert.Equal("fylke", optionsProvider1.Id);
        Assert.Equal("kommune", optionsProvider2.Id);
    }

    [Fact]
    public void GetOptionsProvider_CustomOptionsProvider_ShouldReturnCustomType()
    {
        using var fixture = Fixture.Create(services =>
        {
            services.AddSingleton<IAppOptionsProvider, CountryAppOptionsProvider>();
        });
        var factory = fixture.Factory;

        IAppOptionsProvider optionsProvider = factory.GetOptionsProvider("country");

        Assert.IsType<CountryAppOptionsProvider>(optionsProvider);
        Assert.Equal("country", optionsProvider.Id);
    }

    [Fact]
    public void GetOptionsProvider_CustomOptionsProviderWithUpperCase_ShouldReturnCustomType()
    {
        using var fixture = Fixture.Create(services =>
        {
            services.AddSingleton<IAppOptionsProvider, CountryAppOptionsProvider>();
        });
        var factory = fixture.Factory;

        IAppOptionsProvider optionsProvider = factory.GetOptionsProvider("Country");

        Assert.IsType<CountryAppOptionsProvider>(optionsProvider);
        Assert.Equal("country", optionsProvider.Id);
    }

    [Fact]
    public async Task GetParameters_CustomOptionsProviderWithUpperCase_ShouldReturnCustomType()
    {
        using var fixture = Fixture.Create(services =>
        {
            services.AddSingleton<IAppOptionsProvider, CountryAppOptionsProvider>();
        });
        var factory = fixture.Factory;

        IAppOptionsProvider optionsProvider = factory.GetOptionsProvider("Country");

        AppOptions options = await optionsProvider.GetAppOptions(
            LanguageConst.Nb,
            new Dictionary<string, string>() { { "key", "value" } }
        );
        Assert.Equal("value", options.Parameters.First(x => x.Key == "key").Value);
    }

    private class CountryAppOptionsProvider : IAppOptionsProvider
    {
        public string Id { get; set; } = "country";

        public Task<AppOptions> GetAppOptions(string? language, Dictionary<string, string> keyValuePairs)
        {
            var options = new AppOptions
            {
                Options = new List<AppOption>
                {
                    new() { Label = "Norge", Value = "47" },
                    new() { Label = "Sverige", Value = "46" },
                },

                Parameters = keyValuePairs!,
            };

            return Task.FromResult(options);
        }
    }
}
