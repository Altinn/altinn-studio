using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using static Altinn.Studio.Cli.Upgrade.Forms.ApiUses;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The Maskinporten APIs v9 removed. A v9 app has one Maskinporten client, which Altinn Studio provisions, and
/// <c>IMaskinportenClient</c> gets its tokens. Which scopes an app needs and which credentials it has decide how its
/// code moves, so a person moves it.
/// </summary>
internal static class RemovedMaskinportenApis
{
    private const string Package = "Altinn.ApiClients.Maskinporten";

    private static readonly IReadOnlySet<string> _tokenProviderTypes = Names(
        "IMaskinportenTokenProvider",
        "MaskinportenJwkTokenProvider",
        "IX509CertificateProvider"
    );
    private static readonly IReadOnlySet<string> _tokenProviderCalls = Names("AddMaskinportenJwkTokenProvider");
    private static readonly IReadOnlySet<string> _statusHandlers = Names(
        "EformidlingStatusCheckEventHandler",
        "EformidlingStatusCheckEventHandler2"
    );
    private static readonly IReadOnlySet<string> _clientOverrideCalls = Names(
        "ConfigureMaskinportenClient",
        "WithMaskinportenConfig"
    );

    /// <summary>
    /// The types of <c>Altinn.App.Core</c> that wrapped the package, and their namespace, which a using directive does
    /// not compile with in v9 either. The provider's own methods are not found by their name: the client of v9 has
    /// <c>GetAltinnExchangedToken</c> too.
    /// </summary>
    public static readonly RemovedApi TokenProvider = new(
        "v9.api.replaceTokenProvider",
        "The obsolete Maskinporten types in Altinn.App.Core (IMaskinportenTokenProvider, "
            + "MaskinportenJwkTokenProvider, AddMaskinportenJwkTokenProvider, IX509CertificateProvider) are removed "
            + "in v9, together with their namespace Altinn.App.Core.Internal.Maskinporten, so its using directives "
            + "must go as well. Use the built-in IMaskinportenClient instead: inject it and call "
            + "GetAccessToken(scopes)/GetAltinnExchangedToken(scopes), or attach authorization to an HttpClient "
            + "registration with UseMaskinportenAuthorization(scopes)/UseMaskinportenAltinnAuthorization(scopes). "
            + "It needs no configuration: an app has one Maskinporten identity, and Studio provisions its "
            + "credentials automatically when the app is deployed. If this app needs scopes the provisioned "
            + "client does not have, declare them on it in Studio. If it authenticates with a PKCS#12 certificate "
            + "or a certificate-store thumbprint, that integration cannot move to the built-in client as it "
            + "stands - either register a JWK in Maskinporten, or keep the integration on a client of its own "
            + "with the Altinn.ApiClients.Maskinporten package. To exercise this integration from a local run, "
            + "supply a test client with studioctl app maskinporten set: a local run cannot use the credentials "
            + "Studio provisions, and Maskinporten grants scopes per client registration, so that client needs the "
            + "same scopes. The Maskinporten settings step lists the ones this app appears to need. Usages found:",
        file =>
            Types(file.Root, _tokenProviderTypes)
                .Concat(Calls(file.Root, _tokenProviderCalls))
                .Concat(Usings(file.Root, "Altinn.App.Core.Internal.Maskinporten"))
    );

    /// <summary>
    /// The handlers that checked the status of an eFormidling shipment used the Maskinporten types above. v9 has neither:
    /// its eFormidling service task waits for the receipt itself.
    /// </summary>
    public static readonly RemovedApi StatusHandlers = new(
        "v9.api.removeStatusHandlers",
        "The eFormidling status check handlers are removed in v9: naming either "
            + "EformidlingStatusCheckEventHandler or EformidlingStatusCheckEventHandler2 fails to compile. Nothing "
            + "needs to take their place - the v9 eFormidling service task waits for the delivery confirmation "
            + "itself, polling the integration point and advancing the process only once delivery is confirmed, so "
            + "there is no status check left to register. They are not replaced by the Maskinporten client either. "
            + "Remove these references and any DI registration of the handlers; eFormidling itself is registered "
            + "with services.AddEFormidling().WithMetadata<T>(). Usages found:",
        file => Types(file.Root, _statusHandlers)
    );

    /// <summary>
    /// v8 brought the package to the app through <c>Altinn.App.Core</c>, and v9 does not. So code that uses it compiles
    /// in v9 only when the project references the package itself.
    /// </summary>
    public static readonly RemovedApi UndeclaredPackage = new(
        "v9.api.resolveClientPackage",
        "This app uses the external Altinn.ApiClients.Maskinporten package, which v8 supplied transitively "
            + "through Altinn.App.Core. v9 no longer depends on it, so these files will not compile as-is. Either "
            + "declare the package explicitly in App.csproj (<PackageReference Include=\"Altinn.ApiClients.Maskinporten\" "
            + "Version=\"...\" />), or migrate to the built-in IMaskinportenClient, which every v9 app already has "
            + "and which Studio configures automatically when the app is deployed. Usages found:",
        file => Declared(file) == Reference.None ? PackageUses(file) : []
    );

    /// <summary>A condition leaves the package out of some builds, and the code that uses it is in all of them.</summary>
    public static readonly RemovedApi ConditionalPackage = new(
        "v9.api.checkConditionalPackage",
        "This app declares the external Altinn.ApiClients.Maskinporten package behind an MSBuild condition, so "
            + "only some builds get it - while the code using it below is compiled unconditionally. v9 no longer "
            + "supplies the package transitively, so every build that does not match the condition now fails. Either "
            + "declare the reference unconditionally, or migrate to the built-in IMaskinportenClient, which every v9 "
            + "app already has and which Studio configures automatically when the app is deployed. Usages found:",
        file => Declared(file) == Reference.Conditional ? PackageUses(file) : []
    );

    public static readonly RemovedApi DeclaredPackage = new(
        "v9.api.reviewClientPackage",
        "This app declares its own Altinn.ApiClients.Maskinporten package reference, so the code below keeps "
            + "working in v9 - no action is required. Worth knowing: every v9 app now has a built-in "
            + "IMaskinportenClient, configured automatically when the app is deployed from Studio, so the external "
            + "package is a second set of credentials to maintain and rotate. Migrating to the built-in client "
            + "(GetAccessToken/GetAltinnExchangedToken, or UseMaskinportenAuthorization on an HttpClient "
            + "registration) lets you retire your own client registration and key. Usages found:",
        file => Declared(file) == Reference.Always ? PackageUses(file) : []
    )
    {
        Manual = false,
    };

    /// <summary>
    /// A v9 app has one Maskinporten identity, and the libraries do not read its credentials from the configuration of
    /// the app. Whether the scopes belong on the provisioned client, or the integration on a client of its own, is for a
    /// person to say.
    /// </summary>
    public static readonly RemovedApi ClientOverride = new(
        "v9.api.removeClientOverride",
        "This app configures the built-in Maskinporten client, which v9 does not allow: "
            + "ConfigureMaskinportenClient and WithMaskinportenConfig are removed and these call sites will not "
            + "compile. An app has one Maskinporten identity, the client Studio provisions for it, and its "
            + "credentials are no longer read from the app's configuration at all. If this call was adding scopes, "
            + "declare them on the provisioned client in Studio instead. If it configured a Maskinporten client for "
            + "the app's own integration, give that integration its own client - the Altinn.ApiClients.Maskinporten "
            + "package is the supported way to bring your own credentials - and leave the built-in client alone: it "
            + "is what mints the service owner tokens this app's process transitions run on. Where a call names a "
            + "configuration section, the Maskinporten settings step reports that section; if it holds the client "
            + "you use for local runs, paste it into studioctl app maskinporten set before deleting it. A local "
            + "run cannot use the credentials Studio provisions, and Maskinporten grants scopes per client "
            + "registration, so that client needs the same scopes; the scope list in that step names them. Call "
            + "sites found:",
        file => Calls(file.Root, _clientOverrideCalls)
    );

    // Names only the package has, and the methods that register it. AddMaskinportenHttpMessageHandler is not one: the
    // client of v9 has it too.
    private static readonly IReadOnlySet<string> _packageTypes = Names(
        "SettingsJwkClientDefinition",
        "SettingsX509ClientDefinition",
        "Pkcs12ClientDefinition",
        "CertificateStoreClientDefinition",
        "MaskinportenClientDefinitionHelper",
        "ClientDefinitionInstanceKeys",
        "MaskinportenHttpMessageHandlerFactory"
    );
    private static readonly IReadOnlySet<string> _packageMethods = Names(
        "AddMaskinportenHttpClient",
        "RegisterMaskinportenClientDefinition",
        "AddClientDefinitionInstance"
    );

    // Names an app gives its own Maskinporten code too, which are the package's only where the file imports it.
    private static readonly IReadOnlySet<string> _commonTypes = Names(
        "IMaskinportenService",
        "MaskinportenService",
        "MaskinportenTokenHandler",
        "IClientDefinition"
    );

    private static IEnumerable<ApiUse> PackageUses(ApiFile file)
    {
        var usings = Usings(file.Root, Package).ToList();
        var uses = usings.Concat(Types(file.Root, _packageTypes)).Concat(Calls(file.Root, _packageMethods));
        return usings.Count > 0 ? uses.Concat(Types(file.Root, _commonTypes)) : uses;
    }

    private enum Reference
    {
        None,
        Conditional,
        Always,
    }

    // How the project references the package. A project file that cannot be read is taken to reference none, which
    // tells a person more than they may need rather than less.
    private static Reference Declared(ApiFile file)
    {
        var references =
            file.Project?.References.Packages.Where(package =>
                    package.Operation == ProjectReferenceItems.Operation.Include
                    && string.Equals(package.Name, Package, StringComparison.OrdinalIgnoreCase)
                )
                .ToList()
            ?? [];
        if (references.Count == 0)
            return Reference.None;
        return references.Any(package => !package.Conditional) ? Reference.Always : Reference.Conditional;
    }
}
