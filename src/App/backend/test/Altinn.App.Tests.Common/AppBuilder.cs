using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Tests.Common;

public static class AppBuilder
{
    public static WebApplication Build(
        WebApplicationBuilder? builder = default,
        IEnumerable<KeyValuePair<string, string?>>? configData = default,
        Action<IServiceCollection>? registerCustomAppServices = default,
        Action<IServiceCollection>? overrideAltinnAppServices = default,
        Action<WebApplication>? configurePipeline = default
    )
    {
        // Follow the generated app startup order, with an additional test-only override callback
        // after AddAltinnAppServices. The v8 app template has no corresponding override hook.

        // 0. WebApplication.CreateBuilder()
        builder ??= WebApplication.CreateBuilder();
        builder.Environment.EnvironmentName = "Development";

        builder.Configuration.AddInMemoryCollection([new("GeneralSettings:IsTest", "true")]);

        // The libraries refuse to start without a runtime directory. By default a test host points at one with nothing
        // provisioned, which is what most of these tests assume. A test that wants a client provisioned passes its own
        // runtime directory in configData, which is added after this and therefore wins.
        builder.Configuration.AddInMemoryCollection(RuntimeDirectoryTestEnvironment.VariablesWithNothingProvisioned);

        if (configData is not null)
        {
            builder.Configuration.AddInMemoryCollection(configData);
        }

        // 1. AddAltinnAppControllersWithViews
        Api.Extensions.ServiceCollectionExtensions.AddAltinnAppControllersWithViews(builder.Services);

        // 2. RegisterCustomAppServices
        registerCustomAppServices?.Invoke(builder.Services);

        // 3. AddAltinnAppServices
        Api.Extensions.ServiceCollectionExtensions.AddAltinnAppServices(
            builder.Services,
            builder.Configuration,
            builder.Environment
        );

        // 4. Test-only callback for registrations after Altinn services
        overrideAltinnAppServices?.Invoke(builder.Services);

        // 5. ConfigureAppWebHost
        Api.Extensions.WebHostBuilderExtensions.ConfigureAppWebHost(builder.WebHost, []);

        // 6. UseAltinnAppCommonConfiguration, or the app's own pipeline
        var app = builder.Build();
        if (configurePipeline is null)
        {
            Api.Extensions.WebApplicationBuilderExtensions.UseAltinnAppCommonConfiguration(app);
        }
        else
        {
            configurePipeline(app);
        }

        return app;
    }
}
