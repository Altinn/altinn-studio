using System.Reflection;
using System.Text.Json.Nodes;
using Altinn.App.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Tests.Common;

/// <summary>
/// <para>The runtime configuration a test stands in with. The libraries have no defaults for the keys of runtime
/// configuration, since the runtime, or studioctl for a local run, supplies every one, so a test host gets them from
/// here: in its runtime directory, or as settings for a test that builds them itself.</para>
/// <para>The values are localtest's, as the libraries' defaults had them before.</para>
/// </summary>
public static class TestRuntimeConfiguration
{
    private const string Platform = "http://localhost:5101";

    /// <summary>Every key of runtime configuration a test host needs, with its value.</summary>
    public static IReadOnlyDictionary<string, string?> Values { get; } =
        new Dictionary<string, string?>
        {
            ["GeneralSettings:HostName"] = "local.altinn.cloud",
            ["GeneralSettings:ExternalAppBaseUrl"] = "http://{hostName}/{org}/{app}/",
            ["GeneralSettings:AltinnPartyCookieName"] = "AltinnPartyId",
            ["PlatformSettings:ApiStorageEndpoint"] = $"{Platform}/storage/api/v1/",
            ["PlatformSettings:ApiRegisterEndpoint"] = $"{Platform}/register/api/v1/",
            ["PlatformSettings:ApiProfileEndpoint"] = $"{Platform}/profile/api/v1/",
            ["PlatformSettings:ApiAuthenticationEndpoint"] = $"{Platform}/authentication/api/v1/",
            ["PlatformSettings:ApiAuthorizationEndpoint"] = $"{Platform}/authorization/api/v1/",
            ["PlatformSettings:ApiAccessManagementEndpoint"] = $"{Platform}/accessmanagement/api/v1/",
            ["PlatformSettings:ApiCorrespondenceEndpoint"] = $"{Platform}/correspondence/api/v1/",
            ["PlatformSettings:ApiNotificationEndpoint"] = $"{Platform}/notifications/api/v1/",
            ["PlatformSettings:ApiEventsEndpoint"] = $"{Platform}/events/api/v1/",
            ["PlatformSettings:ApiPdf2Endpoint"] = "http://localhost:5300/pdf",
            ["PlatformSettings:ApiWorkflowEngineEndpoint"] = "http://localhost:9090/api/v1/",
            ["PlatformSettings:Altinn3LibraryApiEndpoint"] =
                "https://studioprodsc.blob.core.windows.net/studioprodsharedcontentcontainer/",
            ["AppSettings:OpenIdWellKnownEndpoint"] = $"{Platform}/authentication/api/v1/openid/",
            ["AppSettings:RuntimeCookieName"] = "AltinnStudioRuntime",
            ["AppSettings:EFormidlingSender"] = "910075918",
            ["PlatformFrontendSettings:PostalCodesUrl"] = "https://altinncdn.no/postcodes/registry.json",
            ["PlatformFrontendSettings:AltinnLogoUrl"] = "https://altinncdn.no/img/Altinn-logo-blue.svg",
            ["PlatformFrontendSettings:HelpCircleIllustrationUrl"] =
                "https://altinncdn.no/img/illustration-help-circle.svg",
            ["PlatformFrontendSettings:LoginUrl"] = $"{Platform}/authentication/api/v1/authentication?goto={{goTo}}",
            ["PlatformFrontendSettings:BrokerApiBaseUrl"] = $"{Platform}/broker/api/v1/",
            ["EFormidlingClientSettings:BaseUrl"] = "http://localhost:9093/api/",
        };

    /// <summary><see cref="PlatformSettings"/> with the values of <see cref="Values"/>.</summary>
    public static PlatformSettings PlatformSettings() => Bind<PlatformSettings>("PlatformSettings");

    /// <summary><see cref="GeneralSettings"/> with the values of <see cref="Values"/>.</summary>
    public static GeneralSettings GeneralSettings() => Bind<GeneralSettings>("GeneralSettings");

    /// <summary><see cref="AppSettings"/> with the values of <see cref="Values"/>.</summary>
    public static AppSettings AppSettings() => Bind<AppSettings>("AppSettings");

    /// <summary><see cref="PlatformFrontendSettings"/> with the values of <see cref="Values"/>.</summary>
    internal static PlatformFrontendSettings PlatformFrontendSettings() =>
        Bind<PlatformFrontendSettings>("PlatformFrontendSettings");

    /// <summary>
    /// <paramref name="settings"/>, with the values of <see cref="Values"/> in the properties the test left without one.
    /// </summary>
    /// <param name="settings">Settings a test built with some values of its own.</param>
    public static T Fill<T>(T settings)
        where T : class, new()
    {
        T complete = Bind<T>(SectionOf<T>());
        foreach (PropertyInfo property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.CanRead && property.CanWrite && property.GetValue(settings) is null)
            {
                property.SetValue(settings, property.GetValue(complete));
            }
        }

        return settings;
    }

    /// <summary>
    /// Gives the settings of <paramref name="services"/> the values of <see cref="Values"/> that nothing else
    /// configured, for a test that builds its services without the libraries' configuration.
    /// </summary>
    /// <param name="services">The services.</param>
    public static IServiceCollection AddTestRuntimeConfiguration(this IServiceCollection services)
    {
        services.PostConfigure<PlatformSettings>(settings => Fill(settings));
        services.PostConfigure<GeneralSettings>(settings => Fill(settings));
        services.PostConfigure<AppSettings>(settings => Fill(settings));
        services.PostConfigure<PlatformFrontendSettings>(settings => Fill(settings));
        return services;
    }

    /// <summary><see cref="Values"/> as the JSON of a file of runtime configuration.</summary>
    public static string Json() => Json(Values);

    /// <summary><paramref name="values"/> as the JSON of a file of runtime configuration.</summary>
    /// <param name="values">The keys, such as <c>GeneralSettings:HostName</c>, and their values.</param>
    public static string Json(IEnumerable<KeyValuePair<string, string?>> values)
    {
        var root = new JsonObject();
        foreach ((string key, string? value) in values)
        {
            string[] path = key.Split(':');
            JsonObject section = root;
            foreach (string name in path[..^1])
            {
                section = (JsonObject)(section[name] ??= new JsonObject());
            }

            section[path[^1]] = value;
        }

        return root.ToJsonString();
    }

    private static string SectionOf<T>() =>
        typeof(T).Name switch
        {
            nameof(Core.Configuration.PlatformSettings) => "PlatformSettings",
            nameof(Core.Configuration.GeneralSettings) => "GeneralSettings",
            nameof(Core.Configuration.AppSettings) => "AppSettings",
            nameof(Core.Configuration.PlatformFrontendSettings) => "PlatformFrontendSettings",
            _ => throw new ArgumentException($"{typeof(T).Name} has no runtime configuration."),
        };

    private static T Bind<T>(string section)
        where T : new()
    {
        var settings = new T();
        new ConfigurationBuilder().AddInMemoryCollection(Values).Build().GetSection(section).Bind(settings);
        return settings;
    }
}
