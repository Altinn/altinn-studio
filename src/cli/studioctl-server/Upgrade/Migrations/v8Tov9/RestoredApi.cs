using System.Text.Json;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// A single API package resolved for every target in this app's NuGet assets. A selected
/// version is a floor. A project reference, missing assets or disagreeing targets give no proof.
/// </summary>
internal sealed record RestoredApi
{
    private RestoredApi(SemanticVersion version) => Version = version;

    internal SemanticVersion Version { get; }

    internal static RestoredApi? Read(string projectFile, PackageTarget.Available selected)
    {
        var project = Path.GetFullPath(projectFile);
        var path = Path.Join(Path.GetDirectoryName(project), "obj", "project.assets.json");
        try
        {
            using var stream = File.OpenRead(path);
            using var assets = JsonDocument.Parse(stream);
            var document = assets.RootElement;
            var restoredProject = Property(Property(Property(document, "project"), "restore"), "projectPath");
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (
                restoredProject.ValueKind != JsonValueKind.String
                || !project.Equals(restoredProject.GetString(), comparison)
            )
                return null;

            return FromTargets(Property(document, "targets"), selected);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // The SDK may use a different assets path. Other migrations can still use the selected target.
            return null;
        }
    }

    internal static RestoredApi? FromTargets(JsonElement targets, PackageTarget.Available selected)
    {
        if (targets.ValueKind != JsonValueKind.Object)
            return null;

        SemanticVersion? version = null;
        foreach (var target in targets.EnumerateObject())
        {
            if (target.Value.ValueKind != JsonValueKind.Object)
                return null;
            var found = false;
            foreach (var library in target.Value.EnumerateObject())
            {
                var separator = library.Name.IndexOf('/');
                if (
                    separator < 0
                    || FormsAppLibrary.FindName(library.Name[..separator]) != FormsAppLibrary.ApiPackageName
                )
                    continue;

                var type = Property(library.Value, "type");
                if (
                    found
                    || type.ValueKind != JsonValueKind.String
                    || !type.ValueEquals("package")
                    || !SemanticVersion.TryParse(library.Name[(separator + 1)..], out var resolved)
                    || resolved.Major != selected.Version.Major
                    || resolved < selected.Version
                    || version is not null && version != resolved
                )
                    return null;

                version = resolved;
                found = true;
            }
            if (!found)
                return null;
        }
        return version is null ? null : new RestoredApi(version);
    }

    private static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;
}
