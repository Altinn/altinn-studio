using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Altinn.Studio.Common.Domain.App;

// Reads the contract's files strictly: a field it does not know, or one it misses, is an error, so the files cannot
// say more than the components that read them understand.
internal static class AppContractParser
{
    private const string FileExtension = ".json";
    private const int MaxPort = 65535;
    private const int MaxPortName = 15;

    private const string EnvironmentPlaceholder = "{environment}";

    private static readonly string[] _placeholders =
    [
        "{org}",
        "{app}",
        "{appVersion}",
        "{runtimeVersion}",
        EnvironmentPlaceholder,
    ];

    public static AppContract Parse(string contract, IReadOnlyDictionary<string, string> runtimeVersionFiles)
    {
        using JsonDocument document = Document(contract, "app-contract.json");
        var root = new Json(document.RootElement, "app-contract.json");
        root.Only("imageLabels", "formsApp");

        Json labels = root.Required("imageLabels");
        labels.Only("runtimeVersion", "formsAppLibraryVersion", "appSpec");
        var imageLabels = new ImageLabels(
            labels.Required("runtimeVersion").String(),
            labels.Required("formsAppLibraryVersion").String(),
            labels.Required("appSpec").String()
        );
        string[] labelNames = [imageLabels.RuntimeVersion, imageLabels.FormsAppLibraryVersion, imageLabels.AppSpec];
        if (labelNames.Distinct(StringComparer.Ordinal).Count() != labelNames.Length)
        {
            throw labels.Error("Each image label needs a name of its own.");
        }

        List<RuntimeVersionSetup> setups = [.. runtimeVersionFiles.Select(Setup).OrderBy(s => s.Version)];
        Json formsApp = root.Required("formsApp");
        formsApp.Only("runtimeVersions");
        List<RuntimeVersionSupport> ranges = [.. formsApp.Required("runtimeVersions").Items().Select(Range)];
        foreach (RuntimeVersionSupport range in ranges)
        {
            if (!setups.Any(s => s.Version == range.Version))
            {
                throw new InvalidDataException(
                    $"app-contract.json gives the forms app library {range.From.Value} runtime version {range.Version}, which "
                        + $"has no runtime-versions/{range.Version}{FileExtension}."
                );
            }
        }

        RuntimeVersionSupport[] ordered = [.. ranges.OrderBy(r => r.From)];
        for (int i = 1; i < ordered.Length; i++)
        {
            if (ordered[i].From < ordered[i - 1].Before)
            {
                throw new InvalidDataException(
                    $"app-contract.json has overlapping library versions for runtime versions "
                        + $"{ordered[i - 1].Version} and {ordered[i].Version}."
                );
            }
        }

        return new AppContract(imageLabels, [.. ordered], [.. setups]);
    }

    private static RuntimeVersionSupport Range(Json entry)
    {
        entry.Only("runtimeVersion", "libraryVersions");
        RuntimeVersion version = Version(entry.Required("runtimeVersion"));
        Json versions = entry.Required("libraryVersions");
        versions.Only("from", "before");
        try
        {
            return RuntimeVersionSupport.Create(
                version,
                SemanticVersion(versions.Required("from")),
                SemanticVersion(versions.Required("before"))
            );
        }
        catch (ArgumentException e)
        {
            throw new InvalidDataException($"{entry.Path}: {e.Message}", e);
        }
    }

    private static RuntimeVersionSetup Setup(KeyValuePair<string, string> file)
    {
        string name = $"runtime-versions/{file.Key}";
        string number = file.Key.EndsWith(FileExtension, StringComparison.Ordinal)
            ? file.Key.Substring(0, file.Key.Length - FileExtension.Length)
            : string.Empty;
        if (!RuntimeVersion.TryParse(number, out RuntimeVersion version))
        {
            throw new InvalidDataException($"{name} is not named for a runtime version, such as 9.json.");
        }

        using JsonDocument document = Document(file.Value, name);
        var root = new Json(document.RootElement, name);
        root.Only("ports", "routes", "health", "startupValues", "runtimeDirectory", "runtimeConfiguration", "formsApp");
        RuntimeDirectory directory = Directory(root.Required("runtimeDirectory"));
        ValueList<Port> ports = Ports(root.Required("ports"));
        return new RuntimeVersionSetup(
            version,
            ports,
            [.. root.Required("routes").Items().Select(route => Route(route, ports))],
            Health(root.Required("health"), ports),
            StartupValues(root.Required("startupValues")),
            directory,
            Keys(root.Required("runtimeConfiguration"), []),
            FormsApp(root.Required("formsApp"), directory)
        );
    }

    private static FormsAppSetup FormsApp(Json formsApp, RuntimeDirectory directory)
    {
        formsApp.Only("configurationOrder", "provisionedSecrets", "features", "runtimeConfiguration");
        var sections = new List<ProvisionedSecretSection>();
        foreach ((string fileName, Json file) in formsApp.Required("provisionedSecrets").Properties())
        {
            file.Only("section");
            if (!directory.ProvisionedSecrets.Files.Any(f => f.Name == fileName))
            {
                throw file.Error($"{fileName} is not a file of the runtime directory's provisioned secrets.");
            }

            sections.Add(new ProvisionedSecretSection(fileName, file.Required("section").String()));
        }

        ValueList<Feature> features = Features(formsApp.Required("features"));
        return new FormsAppSetup(
            ConfigurationOrder(formsApp.Required("configurationOrder")),
            [.. sections],
            features,
            Keys(formsApp.Required("runtimeConfiguration"), features)
        );
    }

    private static ValueList<Feature> Features(Json features) =>
        [
            .. features
                .Properties()
                .Select(feature =>
                {
                    feature.Value.Only("onlyIn");
                    return new Feature(feature.Name, Environments(feature.Value.Optional("onlyIn")));
                }),
        ];

    private static ValueList<RuntimeConfigurationKey> Keys(Json keys, ValueList<Feature> features)
    {
        var result = new List<RuntimeConfigurationKey>();
        foreach ((string name, Json key) in keys.Properties())
        {
            key.Only("required", "appliesWhileRunning", "deployed", "localRun", "unavailableIn");
            result.Add(
                new RuntimeConfigurationKey(
                    name,
                    Requirement(key.Required("required"), features),
                    key.Required("appliesWhileRunning").Boolean(),
                    key.Optional("deployed") is { } deployed ? Enum<RuntimeConfigurationFile>(deployed) : null,
                    key.Required("localRun").Boolean(),
                    Environments(key.Optional("unavailableIn"))
                )
            );
        }

        return [.. result];
    }

    private static KeyRequirement Requirement(Json required, ValueList<Feature> features)
    {
        if (required.IsString)
        {
            return required.String() switch
            {
                "always" => new KeyRequirement.Always(),
                "optional" => new KeyRequirement.NotRequired(),
                string other => throw required.Error($"{other} is not always, optional or a feature."),
            };
        }

        // Only the forms app library has features, so a key every app gets cannot depend on one.
        required.Only("feature");
        string feature = required.Required("feature").String();
        return features.Any(f => f.Name == feature)
            ? new KeyRequirement.ForFeature(feature)
            : throw required.Error($"{feature} is not one of the forms app library's features.");
    }

    private static ValueList<RuntimeEnvironment> Environments(Json? list)
    {
        var environments = new List<RuntimeEnvironment>();
        foreach (Json item in list?.Items() ?? [])
        {
            string name = item.String();
            if (name == "prod" || !RuntimeEnvironment.TryParse(name, out RuntimeEnvironment environment))
            {
                throw item.Error($"{name} is not an environment's name, such as production or tt02.");
            }

            environments.Add(environment);
        }

        return [.. environments];
    }

    // The file names a value in camel case, such as appSecrets for AppSecrets.
    private static T Enum<T>(Json value)
        where T : struct
    {
        string name = value.String();
        T known = default;
        // Only a name of one value: Enum.TryParse also takes numbers and lists such as "a, b".
        bool parsed =
            AsciiText.IsLower(name[0])
            && name.All(AsciiText.IsLetter)
            && System.Enum.TryParse(char.ToUpperInvariant(name[0]) + name.Substring(1), out known);
        return parsed ? known : throw value.Error($"{name} is not a {typeof(T).Name}.");
    }

    private static ValueList<Port> Ports(Json list)
    {
        var ports = new List<Port>();
        foreach (Json item in list.Items())
        {
            item.Only("name", "port");
            string name = item.Required("name").String();
            Json number = item.Required("port");
            if (
                name.Length > MaxPortName
                || !AsciiText.IsLower(name[0])
                || !name.All(c => AsciiText.IsLower(c) || AsciiText.IsDigit(c) || c == '-')
            )
            {
                throw item.Error($"{name} is not a port's name: lowercase letters, digits and hyphens, up to 15.");
            }

            if (number.Integer() is < 1 or > MaxPort)
            {
                throw number.Error("This is not a TCP port.");
            }

            if (ports.Any(p => p.Name == name || p.Number == number.Integer()))
            {
                throw item.Error($"{name} or its number is there twice.");
            }

            ports.Add(new Port(name, number.Integer()));
        }

        return ports.Count > 0 ? [.. ports] : throw list.Error("The app listens on at least one port.");
    }

    private static Route Route(Json route, ValueList<Port> ports)
    {
        route.Only("path", "port");
        return new Route(Path(route.Required("path")), PortName(route.Required("port"), ports));
    }

    private static HealthChecks Health(Json health, ValueList<Port> ports)
    {
        health.Only("startup", "readiness", "liveness");
        return new HealthChecks(
            Check(health.Required("startup"), ports),
            Check(health.Required("readiness"), ports),
            Check(health.Required("liveness"), ports)
        );

        static HealthCheck Check(Json check, ValueList<Port> ports)
        {
            check.Only("port", "path");
            return new HealthCheck(PortName(check.Required("port"), ports), Path(check.Required("path")));
        }
    }

    private static string PortName(Json value, ValueList<Port> ports)
    {
        string name = value.String();
        return ports.Any(p => p.Name == name) ? name : throw value.Error($"No port is named {name}.");
    }

    private static string Path(Json value)
    {
        string path = value.String();
        return path[0] == '/' ? path : throw value.Error($"{path} does not start with /.");
    }

    private static ValueList<StartupValue> StartupValues(Json list)
    {
        var values = new List<StartupValue>();
        foreach (Json item in list.Items())
        {
            item.Only("name", "deployed", "localRun");
            string name = item.Required("name").String();
            if (values.Any(v => v.Name == name))
            {
                throw item.Error($"{name} is there twice.");
            }

            StartupValueSource deployed = Source(item.Required("deployed"), values, deployed: true);
            StartupValueSource? localRun = item.Optional("localRun") is { } local
                ? Source(local, values, deployed: false)
                : null;
            values.Add(new StartupValue(name, deployed, localRun));
        }

        return [.. values];
    }

    private static StartupValueSource Source(Json source, List<StartupValue> before, bool deployed)
    {
        (string variant, Json value) = source.Variant(
            "value",
            "byEnvironment",
            "format",
            "fieldRef",
            "attributes",
            "studioctl"
        );
        StartupValueSource result = variant switch
        {
            "value" => new StartupValueSource.Fixed(value.String()),
            "byEnvironment" => ByEnvironment(value),
            "format" => new StartupValueSource.Format(Template(value, before, deployed)),
            "fieldRef" when deployed => new StartupValueSource.FieldRef(value.String()),
            "attributes" => new StartupValueSource.Attributes([
                .. value.Items().Select(a => Attribute(a, before, deployed)),
            ]),
            "studioctl" when !deployed => Studioctl(value),
            _ => throw source.Error($"{variant} is not a source {(deployed ? "a deploy" : "a local run")} has."),
        };
        return result;
    }

    private static ResourceAttributeTemplate Attribute(Json attribute, List<StartupValue> before, bool deployed)
    {
        attribute.Only("name", "value");
        return new ResourceAttributeTemplate(
            attribute.Required("name").String(),
            Template(attribute.Required("value"), before, deployed)
        );
    }

    private static StartupValueSource.ByEnvironment ByEnvironment(Json value)
    {
        value.Only("values", "otherwise");
        var values = new List<EnvironmentValue>();
        foreach ((string name, Json environmentValue) in value.Required("values").Properties())
        {
            if (name == "prod" || !RuntimeEnvironment.TryParse(name, out RuntimeEnvironment environment))
            {
                throw environmentValue.Error($"{name} is not an environment's name, such as production or tt02.");
            }

            values.Add(new EnvironmentValue(environment, environmentValue.String()));
        }

        return new StartupValueSource.ByEnvironment([.. values], value.Required("otherwise").String());
    }

    private static StartupValueSource.Studioctl Studioctl(Json value)
    {
        value.Only("optional");
        return new StartupValueSource.Studioctl(value.Required("optional").Boolean());
    }

    // A placeholder the runtime does not fill, or a value that a variable set later would give, would reach the app
    // as it is.
    private static string Template(Json value, List<StartupValue> before, bool deployed)
    {
        string template = value.String();
        int i = 0;
        while (i < template.Length)
        {
            if (template[i] == '{')
            {
                string? placeholder = _placeholders.FirstOrDefault(p =>
                    string.CompareOrdinal(template, i, p, 0, p.Length) == 0
                );
                if (placeholder is null)
                {
                    throw value.Error(
                        $"'{template}' has a placeholder that is not one of {string.Join(", ", _placeholders)}."
                    );
                }

                // A local run is in no environment.
                if (placeholder == EnvironmentPlaceholder && !deployed)
                {
                    throw value.Error(
                        $"'{template}' has {EnvironmentPlaceholder}, which a local run has no value for."
                    );
                }

                i += placeholder.Length;
            }
            else if (template[i] == '$' && i + 1 < template.Length && template[i + 1] == '(')
            {
                int end = template.AsSpan(i).IndexOf(')');
                int close = end < 0 ? -1 : i + end;
                string name = close < 0 ? string.Empty : template.Substring(i + 2, close - i - 2);
                if (!deployed || !before.Any(v => v.Name == name))
                {
                    throw value.Error(
                        $"'{template}' refers to a startup value that a {(deployed ? "deploy" : "local run")} has not set before it."
                    );
                }

                i = close + 1;
            }
            else
            {
                i++;
            }
        }

        return template;
    }

    private static RuntimeDirectory Directory(Json directory)
    {
        directory.Only("runtimeConfiguration", "appSecrets", "provisionedSecrets");
        return new RuntimeDirectory(
            Subdirectory(directory.Required("runtimeConfiguration")),
            Subdirectory(directory.Required("appSecrets")),
            Subdirectory(directory.Required("provisionedSecrets"))
        );
    }

    private static RuntimeSubdirectory Subdirectory(Json subdirectory)
    {
        subdirectory.Only("name", "files");
        var files = new List<RuntimeFile>();
        foreach (Json file in subdirectory.Required("files").Items())
        {
            file.Only("name", "optional");
            files.Add(new RuntimeFile(file.Required("name").String(), file.Optional("optional")?.Boolean() ?? false));
        }

        return new RuntimeSubdirectory(subdirectory.Required("name").String(), [.. files]);
    }

    private static ValueList<ConfigurationSource> ConfigurationOrder(Json list)
    {
        var sources = new List<ConfigurationSource>();
        foreach (Json item in list.Items())
        {
            ConfigurationSource known = Enum<ConfigurationSource>(item);
            if (sources.Contains(known))
            {
                throw item.Error($"{known} is there twice.");
            }

            sources.Add(known);
        }

        return [.. sources];
    }

    private static RuntimeVersion Version(Json value) =>
        RuntimeVersion.TryCreate(value.Integer(), out RuntimeVersion version)
            ? version
            : throw value.Error("This is not a runtime version.");

    private static SemanticVersion SemanticVersion(Json value) =>
        Domain.SemanticVersion.TryParse(value.String(), out SemanticVersion? version)
            ? version
            : throw value.Error("This is not a semantic version.");

    private static JsonDocument Document(string json, string name)
    {
        try
        {
            // A key twice would leave which value counts to the reader.
            return JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{name} is not JSON: {e.Message}", e);
        }
    }

    // A value in one of the files, and where it is, for the errors.
    private readonly struct Json(JsonElement element, string path)
    {
        public string Path { get; } = path;

        public void Only(params string[] names)
        {
            foreach (JsonProperty property in Object().EnumerateObject())
            {
                if (Array.IndexOf(names, property.Name) < 0)
                {
                    throw Error($"{property.Name} is not a field here. The fields are {string.Join(", ", names)}.");
                }
            }
        }

        public Json Required(string name) => Optional(name) ?? throw Error($"{name} is missing.");

        public Json? Optional(string name) =>
            Object().TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null
                ? new Json(value, $"{Path}/{name}")
                : null;

        public (string Name, Json Value) Variant(params string[] names)
        {
            Only(names);
            List<(string Name, Json Value)> set = [.. Properties()];
            return set.Count == 1 ? set[0] : throw Error($"Set one of {string.Join(", ", names)}.");
        }

        public List<(string Name, Json Value)> Properties()
        {
            string path = Path;
            return Object().EnumerateObject().Select(p => (p.Name, new Json(p.Value, $"{path}/{p.Name}"))).ToList();
        }

        public List<Json> Items()
        {
            if (element.ValueKind != JsonValueKind.Array)
            {
                throw Error("This is not a list.");
            }

            string path = Path;
            return element
                .EnumerateArray()
                .Select((item, i) => new Json(item, $"{path}/{i.ToString(CultureInfo.InvariantCulture)}"))
                .ToList();
        }

        public string String() =>
            element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } value
                ? value
                : throw Error("This is not a string that has text.");

        public int Integer() =>
            element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int value)
                ? value
                : throw Error("This is not a whole number.");

        public bool Boolean() =>
            element.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? element.GetBoolean()
                : throw Error("This is not true or false.");

        public bool IsString => element.ValueKind == JsonValueKind.String;

        public InvalidDataException Error(string message) => new($"{Path}: {message}");

        private JsonElement Object() =>
            element.ValueKind == JsonValueKind.Object ? element : throw Error("This is not an object.");
    }
}
