using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class LaunchSettingsMigration
{
    private const string AspNetCoreEnvironment = "ASPNETCORE_ENVIRONMENT";
    private const string DevelopmentEnvironment = "Development";

    /// <summary>Brings <c>Properties/launchSettings.json</c> in line with what a v9 app needs.</summary>
    internal static async Task<MigrationResult> Plan(UpgradeApp app, CancellationToken token)
    {
        var path = AppPath.Combine(app.ProjectDirectory, AppPaths.LaunchSettingsInProject);
        var file = await app.Read(path, token);
        var actualPath = file?.Path ?? path;
        var site = UpgradeEvidence.File(app.EvidencePath(actualPath));
        var displayFile = app.DisplayPath(actualPath);
        var findings = new List<UpgradeFinding>();

        TextFile? doc = null;
        JsonObject profiles;
        if (file is null)
        {
            profiles = new JsonObject();
        }
        else if (file.TryAsText(out var decoded))
        {
            doc = decoded;
            profiles = ReadProfiles(decoded.Text, findings, site, displayFile);
        }
        else
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "launch.invalidJson",
                    $"Could not parse {displayFile}. Writing standard launch settings.",
                    [site]
                )
            );
            profiles = new JsonObject();
        }

        Migrate(profiles);
        var migrated = profiles.ToJsonString(UpgradeJson.Indented);

        WorkspaceEdit.WriteFile edit;
        if (doc is { } textDoc)
        {
            if (textDoc.ReplacePreservingFormat(migrated) is not { } replacement)
                return new MigrationResult(
                    findings: [UpgradeFinding.Skip("launch.current", "Launch settings already up to date", [site])]
                );
            edit = replacement;
        }
        else if (file is not null)
        {
            edit = file.Replace(TextContent.Create(migrated, TextFormat.Default).Encode());
        }
        else
        {
            edit = app.CreateText(path, migrated);
        }

        findings.Add(UpgradeFinding.Changed("launch.updated", "Launch settings migrated", [site]));
        return new MigrationResult(findings: findings, edits: [edit]);
    }

    private static JsonObject ReadProfiles(
        string text,
        List<UpgradeFinding> findings,
        UpgradeEvidence site,
        string displayFile
    )
    {
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject();

        try
        {
            if (JsonNode.Parse(text) is JsonObject root)
                return root;
            findings.Add(
                UpgradeFinding.Warning(
                    "launch.notObject",
                    $"{displayFile} does not contain a JSON object. Writing standard launch settings.",
                    [site]
                )
            );
        }
        catch (JsonException)
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "launch.invalidJson",
                    $"Could not parse {displayFile}. Writing standard launch settings.",
                    [site]
                )
            );
        }

        return new JsonObject();
    }

    private static void Migrate(JsonObject root)
    {
        root.Remove("iisSettings");

        var profiles = root["profiles"] as JsonObject;
        if (profiles is null)
        {
            profiles = new JsonObject();
            root["profiles"] = profiles;
        }

        RemoveIisProfiles(profiles);
        var appProfile = ResolveAppProfile(profiles);

        // studioctl gives every local run its address, which overrides the launch profile's.
        appProfile.Remove("applicationUrl");
        if (!appProfile.ContainsKey("dotnetRunMessages"))
            appProfile["dotnetRunMessages"] = true;
    }

    private static void RemoveIisProfiles(JsonObject profiles)
    {
        var profileNames = profiles
            .Where(profile => IsIisProfile(profile.Key, profile.Value as JsonObject))
            .Select(profile => profile.Key)
            .ToList();

        foreach (var profileName in profileNames)
        {
            profiles.Remove(profileName);
        }
    }

    private static bool IsIisProfile(string profileName, JsonObject? profile)
    {
        if (profileName.Contains("IIS", StringComparison.OrdinalIgnoreCase))
            return true;

        return string.Equals(GetString(profile?["commandName"]), "IISExpress", StringComparison.Ordinal);
    }

    private static JsonObject ResolveAppProfile(JsonObject profiles)
    {
        if (profiles["App"] is JsonObject appProfile)
        {
            profiles.Remove("AppRef");
            return appProfile;
        }

        if (profiles["AppRef"] is JsonObject appRefProfile)
        {
            profiles.Remove("AppRef");
            profiles["App"] = appRefProfile;
            return appRefProfile;
        }

        var newAppProfile = new JsonObject
        {
            ["commandName"] = "Project",
            ["dotnetRunMessages"] = true,
            ["launchBrowser"] = false,
            ["environmentVariables"] = new JsonObject { [AspNetCoreEnvironment] = DevelopmentEnvironment },
        };
        profiles["App"] = newAppProfile;
        return newAppProfile;
    }

    private static string? GetString(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }
}
