using Altinn.Studio.Cli.Upgrade.Forms;
using static Altinn.Studio.Cli.Upgrade.Forms.ApiUses;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The Key Vault code v9 has no place for. The runtime operator reads the service owner's vault and writes the
/// secrets the app may read into the app's configuration, so a v9 app reads a secret like any other setting, and its
/// pods have no Key Vault credential.
/// </summary>
internal static class RemovedKeyVaultApis
{
    private const string SecretsNamespace = "Altinn.App.Core.Internal.Secrets";
    private const string ClientsNamespace = "Altinn.App.Core.Infrastructure.Clients.KeyVault";

    private static readonly IReadOnlyDictionary<string, string> _secretsTypes = new Dictionary<string, string>(
        StringComparer.Ordinal
    )
    {
        ["ISecretsClient"] = SecretsNamespace,
        ["SecretsClient"] = ClientsNamespace,
        ["SecretsLocalClient"] = ClientsNamespace,
    };

    private static readonly IReadOnlySet<string> _secretsTypeNames = _secretsTypes.Keys.ToHashSet(
        StringComparer.Ordinal
    );

    // What an app writes to read Key Vault as configuration itself: the configuration provider, and the settings of
    // the credential that pods no longer mount. AppConfigurationCalls removes the library's own provider, or tells a
    // person.
    private static readonly IReadOnlySet<string> _configurationProvider = Names("AddAzureKeyVault");
    private static readonly IReadOnlySet<string> _credentialSettings = Names("KeyVaultSettings");

    /// <summary>
    /// What <see cref="SecretsClientCalls"/> leaves: code that names <c>ISecretsClient</c> or its implementations,
    /// which v9 removes.
    /// </summary>
    public static readonly RemovedApi SecretsClient = new(
        "v9.api.replaceSecretsClient",
        "v9 has no ISecretsClient. A v9 app reads its secrets through IConfiguration, or the Options pattern: the "
            + "runtime writes the secrets the app may read into its configuration, and a secret named Section--Key is "
            + "the key Section:Key. Take an IConfiguration where the code took an ISecretsClient, and read "
            + "configuration[\"Section:Key\"] where it called GetSecretAsync(\"Section--Key\"). Besides its own secrets, "
            + "whose names start with the app's name and --, the app reads the shared secrets that secrets.names in "
            + "deployment/app.yaml lists. Found at:",
        SecretsUses
    );

    /// <summary>
    /// An app that adds Key Vault to its configuration itself reads it with the credential the runtime no longer
    /// mounts, and with packages the app libraries no longer bring.
    /// </summary>
    public static readonly RemovedApi KeyVaultConfiguration = new(
        "v9.api.removeKeyVaultConfiguration",
        "v9 apps do not read Key Vault as configuration. The runtime writes the app's secrets into its configuration, "
            + "and the pods no longer mount altinn-appsettings-secret, the credential that kvSetting and "
            + "KeyVaultSettings read. Remove the code that adds Key Vault to the configuration, and the package "
            + "references nothing else uses, such as Azure.Extensions.AspNetCore.Configuration.Secrets. To read every "
            + "secret in the vault under its own name, as the configuration provider did, set secrets.all to true in "
            + "deployment/app.yaml. Found at:",
        file =>
            Calls(file.Root, _configurationProvider)
                .Concat(Types(file.Root, _credentialSettings))
                .Concat(Usings(file.Root, "Azure.Extensions.AspNetCore.Configuration.Secrets"))
    );

    // The names of the types where the file imports their namespace, the names written with it, and the using
    // directives that import it.
    private static IEnumerable<ApiUse> SecretsUses(ApiFile file)
    {
        bool Imports(ApiUse use) =>
            _secretsTypes[Class(use.Symbol)] is var @namespace
            && (file.GlobalUsings.Contains(@namespace) || file.Names.Imports(use.At, @namespace));

        var qualified = Qualified(file.Root, SecretsNamespace).Concat(Qualified(file.Root, ClientsNamespace)).ToList();
        var named = Types(file.Root, _secretsTypeNames)
            .Where(Imports)
            .Where(use => !qualified.Any(whole => whole.At.Span.Contains(use.At.Span)));
        return Usings(file.Root, SecretsNamespace)
            .Concat(Usings(file.Root, ClientsNamespace))
            .Concat(qualified)
            .Concat(named);
    }

    // The type a use names: the name, or for a declaration Type : Name, the name in the base list.
    private static string Class(string symbol) =>
        symbol.LastIndexOf(" : ", StringComparison.Ordinal) is var colon and >= 0 ? symbol[(colon + 3)..] : symbol;
}
