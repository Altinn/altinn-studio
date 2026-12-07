using System.Text.Json.Nodes;
using Altinn.Studio.Common;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Removes the keys of runtime configuration from the app's appsettings files. On runtime version 9 the runtime, or
/// studioctl for a local run, supplies every one, and runtime configuration overrides every other source, so a value in
/// a file is never read. The keys come from the app contract. A file that had a value other than the one v8 gave the
/// app is named, since the app may have relied on it.
/// </summary>
internal static class RuntimeConfigurationKeysMigration
{
    /// <summary>
    /// What v8 gave an app for a key, from the app template or the libraries' defaults. Any other value is the app's
    /// own.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> _v8Values = new Dictionary<string, string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["GeneralSettings:HostName"] = "local.altinn.cloud",
        ["GeneralSettings:ExternalAppBaseUrl"] = "http://{hostName}/{org}/{app}/",
        ["GeneralSettings:AltinnPartyCookieName"] = "AltinnPartyId",
        ["AppSettings:OpenIdWellKnownEndpoint"] = "http://localhost:5101/authentication/api/v1/openid/",
        ["AppSettings:RuntimeCookieName"] = "AltinnStudioRuntime",
        ["AppSettings:EFormidlingSender"] = "910075918",
        ["PlatformSettings:ApiStorageEndpoint"] = "http://localhost:5101/storage/api/v1/",
        ["PlatformSettings:ApiRegisterEndpoint"] = "http://localhost:5101/register/api/v1/",
        ["PlatformSettings:ApiProfileEndpoint"] = "http://localhost:5101/profile/api/v1/",
        ["PlatformSettings:ApiAuthenticationEndpoint"] = "http://localhost:5101/authentication/api/v1/",
        ["PlatformSettings:ApiAuthorizationEndpoint"] = "http://localhost:5101/authorization/api/v1/",
        ["PlatformSettings:ApiEventsEndpoint"] = "http://localhost:5101/events/api/v1/",
        ["PlatformSettings:ApiPdf2Endpoint"] = "http://localhost:5300/pdf",
        ["PlatformSettings:ApiNotificationEndpoint"] = "http://localhost:5101/notifications/api/v1/",
        ["PlatformSettings:ApiCorrespondenceEndpoint"] = "http://localhost:5101/correspondence/api/v1/",
        ["PlatformSettings:ApiAccessManagementEndpoint"] = "http://localhost:5101/accessmanagement/api/v1/",
        ["PlatformSettings:ApiWorkflowEngineEndpoint"] = "http://localhost:9090/api/v1/",
        ["PlatformSettings:Altinn3LibraryApiEndpoint"] =
            "https://studioprodsc.blob.core.windows.net/studioprodsharedcontentcontainer/",
        ["PlatformFrontendSettings:PostalCodesUrl"] = "https://altinncdn.no/postcodes/registry.json",
        ["PlatformFrontendSettings:AltinnLogoUrl"] = "https://altinncdn.no/img/Altinn-logo-blue.svg",
        ["PlatformFrontendSettings:HelpCircleIllustrationUrl"] =
            "https://altinncdn.no/img/illustration-help-circle.svg",
    };

    /// <param name="appFolder">The folder with the app's appsettings files</param>
    public static Task<MigrationResult> Migrate(string appFolder) =>
        Migrate(appFolder, KeysOf(AppContractResources.Read(typeof(RuntimeConfigurationKeysMigration).Assembly)));

    /// <param name="appFolder">The folder with the app's appsettings files</param>
    /// <param name="keys">The keys of runtime configuration, such as <c>GeneralSettings:HostName</c></param>
    internal static async Task<MigrationResult> Migrate(string appFolder, IReadOnlyList<string> keys)
    {
        var removed = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        var own = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        var notRemoved = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            await AppSettingsKeyRemoval.Migrate(
                appFolder,
                key.Split(':'),
                removed: (_, file, value) =>
                {
                    Add(removed, file, key);
                    if (IsOwn(key, value))
                    {
                        Add(own, file, key);
                    }
                },
                notRemoved: (_, file) => Add(notRemoved, file, key)
            );
        }

        var messages = new List<UpgradeMessage>();
        foreach ((string file, List<string> fileKeys) in removed)
        {
            messages.Info($"Removed {string.Join(", ", fileKeys)} from {file}: the runtime and studioctl supply them.");
        }

        foreach ((string file, List<string> fileKeys) in own)
        {
            messages.Warn(
                $"{file} had values of its own for {string.Join(", ", fileKeys)}. The runtime's values replace "
                    + "them, so check that the app does not depend on them."
            );
        }

        foreach ((string file, List<string> fileKeys) in notRemoved)
        {
            messages.Todo(
                $"Remove {string.Join(", ", fileKeys)} from {file}: the runtime and studioctl supply them, but they "
                    + "could not be removed automatically."
            );
        }

        return new MigrationResult(messages);
    }

    /// <summary>Every key of runtime version 9's runtime configuration, for any app and for a forms app.</summary>
    internal static IReadOnlyList<string> KeysOf(AppContract contract)
    {
        RuntimeVersionSetup setup = contract.RuntimeVersions.Single(version => version.Version.Number == 9);
        return [.. setup.RuntimeConfiguration.Concat(setup.FormsApp.RuntimeConfiguration).Select(key => key.Name)];
    }

    private static bool IsOwn(string key, JsonNode? value) =>
        !(
            value is JsonValue json
            && json.TryGetValue(out string? text)
            && _v8Values.TryGetValue(key, out string? v8Value)
            && string.Equals(text, v8Value, StringComparison.Ordinal)
        );

    private static void Add(SortedDictionary<string, List<string>> byFile, string file, string key)
    {
        if (!byFile.TryGetValue(file, out List<string>? keys))
        {
            byFile[file] = keys = [];
        }

        keys.Add(key);
    }
}
