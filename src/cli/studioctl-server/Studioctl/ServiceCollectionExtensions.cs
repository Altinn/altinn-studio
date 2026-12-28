namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static class ServiceCollectionExtensions
{
    public static IServiceCollection AddStudioctlServices(this IServiceCollection services)
    {
        services.AddSingleton<AppUpgradeService>();
        services.AddSingleton<RegisterApp>();
        services.AddSingleton<UnregisterApp>();
        services.AddSingleton<LocalRunAcceptance>();
        return services;
    }
}
