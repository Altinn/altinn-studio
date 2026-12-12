namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.CSharpApiMigration;

/// <summary>
/// Warn-only detector for the obsolete Maskinporten surface that <c>Altinn.App.Core</c> used to expose
/// as a thin shim over the external <c>Altinn.ApiClients.Maskinporten</c> package: the
/// <c>IMaskinportenTokenProvider</c>/<c>MaskinportenJwkTokenProvider</c> pair, the
/// <c>AddMaskinportenJwkTokenProvider</c> registration, the <c>IX509CertificateProvider</c> abstraction,
/// and the <c>EformidlingStatusCheckEventHandler</c> that consumed them. All of these are gone in v9.
/// So is the <c>Altinn.App.Core.Internal.Maskinporten</c> namespace the Maskinporten types lived in: a
/// <c>using</c> of it is a compile error of its own, so those directives are reported with the usages.
/// The Maskinporten types are replaced by the built-in <c>IMaskinportenClient</c>; the eFormidling handler
/// has no replacement at all - the v9 eFormidling service task waits for the delivery confirmation itself -
/// so it is reported separately with its own guidance.
/// <para>
/// Unlike <see cref="ExternalMaskinportenPackageDetector"/>, no NuGet reference can bring these back -
/// they were app-lib types, not package types - so this is always a hard break requiring a port. The
/// port is not mechanical: the built-in client authenticates with a JWK only, so an app on a PKCS#12
/// certificate or a certificate-store thumbprint needs a new key registered in Maskinporten before it
/// can move over. Hence reporting rather than rewriting.
/// </para>
/// </summary>
internal sealed class RemovedMaskinportenShimDetector
{
    // A using of this namespace fails to compile in v9 even once nothing in the file uses it, which is what
    // removing the usages below leaves behind - so the directive is a usage to report like the rest.
    private const string MaskinportenShimNamespace = "Altinn.App.Core.Internal.Maskinporten";

    private static readonly IReadOnlySet<string> _removedMaskinportenTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IMaskinportenTokenProvider",
        "MaskinportenJwkTokenProvider",
        "IX509CertificateProvider",
    };

    // Only the registration extension is matched by name. The removed provider's own methods (`GetToken`,
    // `GetAltinnExchangedToken`) are deliberately not: `GetAltinnExchangedToken` is also a method on the
    // replacement IMaskinportenClient, so matching it would flag exactly the code apps are being told to
    // write. Call sites are reached via the interface reference instead.
    private static readonly IReadOnlySet<string> _removedMaskinportenMethods = new HashSet<string>(
        StringComparer.Ordinal
    )
    {
        "AddMaskinportenJwkTokenProvider",
    };

    // The eFormidling status check handlers. Both fell out of the app-facing surface with the Maskinporten
    // shim they consumed, but the guidance they need is an eFormidling one, so they are reported separately.
    // Both are deleted in v9, along with the IEventHandler abstraction they were registered against, so an
    // app naming either one fails to compile - the `2` suffixed handler included, public though it was in v8.
    private static readonly IReadOnlySet<string> _removedEformidlingTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "EformidlingStatusCheckEventHandler",
        "EformidlingStatusCheckEventHandler2",
    };

    private const string MaskinportenSummary =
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
        + "same scopes. The Maskinporten settings step lists the ones this app appears to need. Usages found:";

    private const string EformidlingSummary =
        "The eFormidling status check handlers are removed in v9: naming either "
        + "EformidlingStatusCheckEventHandler or EformidlingStatusCheckEventHandler2 fails to compile. Nothing "
        + "needs to take their place - the v9 eFormidling service task waits for the delivery confirmation "
        + "itself, polling the integration point and advancing the process only once delivery is confirmed, so "
        + "there is no status check left to register. They are not replaced by the Maskinporten client either. "
        + "Remove these references and any DI registration of the handlers; eFormidling itself is registered "
        + "with services.AddEFormidling().WithMetadata<T>(). Usages found:";

    private readonly CSharpSourceScanner _scanner;

    public RemovedMaskinportenShimDetector(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Detect()
    {
        var maskinportenMatches = _scanner.Files.SelectMany(file =>
            CSharpSyntaxQueries
                .TypesImplementing(file, _removedMaskinportenTypes)
                .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedMaskinportenTypes))
                .Concat(CSharpSyntaxQueries.InvokedMethods(file, _removedMaskinportenMethods))
                .Concat(CSharpSyntaxQueries.UsingNamespaces(file, MaskinportenShimNamespace))
        );

        var eformidlingMatches = _scanner.Files.SelectMany(file =>
            CSharpSyntaxQueries
                .TypesImplementing(file, _removedEformidlingTypes)
                .Concat(CSharpSyntaxQueries.TypeReferences(file, _removedEformidlingTypes))
        );

        return WarnOnlyDetector.Combine(
            WarnOnlyDetector.Report(
                new(
                    "Maskinporten",
                    "replaceTokenProvider",
                    "Replace obsolete token providers with IMaskinportenClient"
                ),
                MaskinportenSummary,
                maskinportenMatches
            ),
            WarnOnlyDetector.Report(
                new("eFormidling", "removeStatusHandlers", "Remove status check handlers and registrations"),
                EformidlingSummary,
                eformidlingMatches
            )
        );
    }
}
