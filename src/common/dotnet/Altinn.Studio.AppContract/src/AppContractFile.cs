using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.AppContract;

/// <summary>
/// What the build needs from the contract file, <c>src/common/app-contract/app-contract.json</c>, which is embedded
/// when the tool is built.
/// </summary>
internal sealed record AppContractFile(
    string RuntimeVersionLabel,
    string AltinnAppVersionLabel,
    IReadOnlyList<RuntimeVersionSupport> RuntimeVersions
)
{
    /// <summary>The name of the embedded contract file.</summary>
    public const string ResourceName = "app-contract.json";

    /// <summary>Reads the embedded contract file.</summary>
    public static AppContractFile Load() => Parse(ReadResource(ResourceName));

    /// <summary>Reads a contract file that its schema has validated.</summary>
    /// <exception cref="InvalidDataException">The file does not have what the build needs.</exception>
    public static AppContractFile Parse(string json)
    {
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidDataException("The contract file is empty.");
        string runtimeVersionLabel = Text(root["imageLabels"]?["runtimeVersion"]?["name"], "the runtime version label");
        string altinnAppLabel = Text(root["imageLabels"]?["altinnAppVersion"]?["name"], "the Altinn.App version label");
        var versions = new List<RuntimeVersionSupport>();
        foreach (JsonNode? entry in root["runtimeVersions"]?.AsArray() ?? [])
        {
            long number = entry?["version"]?.GetValue<long>() ?? 0;
            if (!RuntimeVersion.TryCreate(number, out RuntimeVersion version))
            {
                throw new InvalidDataException($"The contract file lists {number}, which is not a runtime version.");
            }

            versions.Add(
                RuntimeVersionSupport.Create(
                    version,
                    Version(entry?["altinnAppVersions"]?["from"], version),
                    Version(entry?["altinnAppVersions"]?["before"], version)
                )
            );
        }

        return new AppContractFile(runtimeVersionLabel, altinnAppLabel, versions);
    }

    /// <summary>Reads a file that is embedded in the tool.</summary>
    public static string ReadResource(string name)
    {
        using Stream stream =
            Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is not embedded in the tool.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Text(JsonNode? node, string what) =>
        node?.GetValue<string>() is { Length: > 0 } text
            ? text
            : throw new InvalidDataException($"The contract file does not name {what}.");

    private static SemanticVersion Version(JsonNode? node, RuntimeVersion runtimeVersion) =>
        SemanticVersion.TryParse(node?.GetValue<string>(), out SemanticVersion? version)
            ? version
            : throw new InvalidDataException(
                $"The Altinn.App versions of runtime version {runtimeVersion} are not semantic versions."
            );
}
