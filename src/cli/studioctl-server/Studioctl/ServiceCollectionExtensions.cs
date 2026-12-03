using Altinn.Studio.StudioctlServer.Studioctl.DataModels;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static class ServiceCollectionExtensions
{
    public static IServiceCollection AddStudioctlServices(this IServiceCollection services)
    {
        services.AddSingleton<AppUpgradeService>();
        services.AddSingleton<AppDataModelService>();
        services.AddSingleton<RegisterApp>();
        services.AddSingleton<UnregisterApp>();
        return services;
    }
}
