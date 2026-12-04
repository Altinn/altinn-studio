using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.AppContract;

/// <summary>
/// What .NET components need from <c>src/common/app-contract/app-contract.json</c>, which this assembly embeds.
/// </summary>
public sealed class AppContractFile
{
    private const string ResourceName = "app-contract.json";

    private static readonly Lazy<AppContractFile> _embedded = new(() => Parse(ReadResource()));

    private AppContractFile(IReadOnlyList<RuntimeVersionSupport> runtimeVersions)
    {
        RuntimeVersions = runtimeVersions;
    }

    /// <summary>The contract this assembly was built with.</summary>
    public static AppContractFile Embedded => _embedded.Value;

    /// <summary>The runtime versions, and the Altinn.App versions that implement each.</summary>
    public IReadOnlyList<RuntimeVersionSupport> RuntimeVersions { get; }

    /// <summary>Reads a contract file that its schema has validated.</summary>
    /// <exception cref="InvalidDataException">The file does not have what this type reads.</exception>
    public static AppContractFile Parse(string json)
    {
        JsonNode root = JsonNode.Parse(json) ?? throw new InvalidDataException("The contract file is empty.");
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

        return new AppContractFile(versions);
    }

    private static string ReadResource()
    {
        using Stream stream =
            typeof(AppContractFile).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static SemanticVersion Version(JsonNode? node, RuntimeVersion runtimeVersion) =>
        SemanticVersion.TryParse(node?.GetValue<string>(), out SemanticVersion? version)
            ? version
            : throw new InvalidDataException(
                $"The Altinn.App versions of runtime version {runtimeVersion} are not semantic versions."
            );
}
