using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class LaunchSettingsMigration
{
    private const string AspNetCoreEnvironment = "ASPNETCORE_ENVIRONMENT";
    private const string DevelopmentEnvironment = "Development";
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new() { WriteIndented = true };

    /// <summary>Brings <c>Properties/launchSettings.json</c> in line with what a v9 app needs.</summary>
    internal static async Task<MigrationResult> Plan(string root, string projectFile, CancellationToken token)
    {
        var folder = Path.GetDirectoryName(projectFile) ?? throw new InvalidDataException("Missing project directory.");
        var file = Path.Combine(folder, AppPaths.LaunchSettingsInProject);
        var site = UpgradeEvidence.File(UpgradeEvidence.Relative(root, file));
        var displayFile = Path.Join(root, site.Path.Replace('/', Path.DirectorySeparatorChar));
        byte[]? bytes = File.Exists(file) ? await File.ReadAllBytesAsync(file, token) : null;
        var findings = new List<UpgradeFinding>();
        string? original = null;
        if (bytes is not null)
        {
            // Match the SDK's BOM detection, while retaining the original bytes to guard the replacement.
            using var reader = new StreamReader(new MemoryStream(bytes));
            original = await reader.ReadToEndAsync(token);
        }
        var profiles = ReadProfiles(original, findings, site, displayFile);
        Migrate(profiles);
        var migrated = profiles.ToJsonString(_jsonSerializerOptions) + Environment.NewLine;
        if (string.Equals(original, migrated, StringComparison.Ordinal))
            return new MigrationResult(
                findings: [UpgradeFinding.Skip("launch.current", "Launch settings already up to date", [site])]
            );

        findings.Add(UpgradeFinding.Changed("launch.updated", "Launch settings migrated", [site]));
        return new MigrationResult(
            findings: findings,
            edits: [new WorkspaceEdit.WriteFile(file, bytes, Encoding.UTF8.GetBytes(migrated))]
        );
    }

    private static JsonObject ReadProfiles(
        string? text,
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
