using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common;

/// <summary>
/// Reads the contract files that a host embeds with <c>src/common/app-contract/app-contract.props</c>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class AppContractResources
{
    private const string ContractResource = "app-contract.json";
    private const string RuntimeVersionResourcePrefix = "runtime-versions/";

    /// <summary>Reads the contract that <paramref name="assembly"/> embeds.</summary>
    /// <exception cref="InvalidOperationException">The assembly does not embed the contract.</exception>
    /// <exception cref="InvalidDataException">A file does not follow the contract's format.</exception>
    public static AppContract Read(Assembly assembly)
    {
        var versions = assembly
            .GetManifestResourceNames()
            .Where(name => name.StartsWith(RuntimeVersionResourcePrefix, StringComparison.Ordinal))
            .ToDictionary(
                name => name.Substring(RuntimeVersionResourcePrefix.Length),
                name => Resource(assembly, name),
                StringComparer.Ordinal
            );
        return AppContract.Parse(Resource(assembly, ContractResource), versions);
    }

    private static string Resource(Assembly assembly, string name)
    {
        using Stream stream =
            assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{assembly.GetName().Name} does not embed {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
