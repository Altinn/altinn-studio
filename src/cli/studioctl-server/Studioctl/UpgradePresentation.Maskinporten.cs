using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static IEnumerable<UpgradeMessage> MaskinportenMessages(UpgradeFinding finding)
    {
        var status = Status(finding);
        switch (finding.Code)
        {
            case "maskinporten.boundSections":
            case "maskinporten.unboundSections":
                yield return new UpgradeMessage(
                    finding.Code == "maskinporten.boundSections" ? BoundSummary : LeftoverSummary,
                    status
                );
                foreach (var section in finding.RequireDetail<MaskinportenSections>().Items)
                    yield return new UpgradeMessage(SectionPath(section), status);
                break;

            case "maskinporten.identifyScopes":
                yield return new UpgradeMessage(UnreadableScopes, status);
                break;

            case "maskinporten.reviewScopes":
                yield return new UpgradeMessage(ScopesSummary, status);
                foreach (var scope in finding.RequireDetail<MaskinportenScopes>().Items)
                {
                    // The installed CLI sorts displayed sites and names the process once even when several
                    // tasks call Fiks. Clients of the report still get every task and its ID.
                    var sites = scope
                        .Origins.Select(ScopeSource)
                        .Distinct(StringComparer.Ordinal)
                        .Order(StringComparer.Ordinal);
                    yield return new UpgradeMessage($"{scope.Name} - {string.Join("; ", sites)}", status);
                }
                yield return new UpgradeMessage(IncompleteScopes, status);
                break;

            default:
                throw new InvalidDataException($"Unknown Maskinporten finding {finding.Code}.");
        }
    }

    private static string SectionPath(MaskinportenSection section) =>
        $"{CheckoutFile(null, section.Path)}: {section.Key}";

    private static string ScopeSource(ScopeOrigin origin) =>
        origin switch
        {
            ScopeOrigin.Code code => ScopePrefix(code.Use)
                + $"{code.Site.Symbol} at {Location(code.Site.Location.RelativePath, code.Site.Location.Line)}",
            ScopeOrigin.FiksTask => $"Fiks: a fiksArkiv service task in {AppPaths.ProjectRelative(AppPaths.Process)}",
            ScopeOrigin.Setting setting => $"configured in {SectionPath(setting.Section)}",
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };

    private static string ScopePrefix(ScopeUse use) =>
        use switch
        {
            ScopeUse.Explicit => "",
            ScopeUse.Fiks => "Fiks: ",
            ScopeUse.Correspondence => "correspondence: ",
            _ => throw new ArgumentOutOfRangeException(nameof(use)),
        };

    private const string BoundSummary =
        "This app fed the built-in Maskinporten client from these configuration sections, which v9 never reads. "
        + "An app has one Maskinporten identity, the client Studio provisions for it, and the app libraries read "
        + "those credentials from the provisioned settings file rather than from the app's configuration. Delete "
        + "the sections; if one holds a private key, that key is worth removing from the repository on its own "
        + "merits. If one holds the client you use for local runs, paste the section into studioctl app "
        + "maskinporten set first, and studioctl provisions the client to the app for local runs the way Studio "
        + "does when the app is deployed. One exception: a default MaskinportenSettings section that configures "
        + "the external Altinn.ApiClients.Maskinporten package, with its Environment and key kept in user "
        + "secrets or a key vault, is still read by that package - keep it. Whatever you do with the section, "
        + "the scopes it names still have to be in place - selected in Studio for the deployed app, and on the "
        + "client you supply for local runs. The scope list below has them, taken from these sections before "
        + "they go. Sections found:";

    private const string LeftoverSummary =
        "These configuration objects look like credentials for the built-in Maskinporten client - they carry "
        + "the keys its settings had - but nothing in the app binds them, and v9 reads nothing there either. "
        + "Most likely leftovers: delete them, and if one is the client you use for local runs, paste it into "
        + "studioctl app maskinporten set first. (An object configuring the external "
        + "Altinn.ApiClients.Maskinporten package is still read by that package and is not reported.) Any "
        + "scopes they name are in the scope list below, which is where to check them before deleting. "
        + "Objects found:";

    private const string ScopesSummary =
        "Maskinporten scopes this app appears to need. The app has one Maskinporten identity and reads whatever "
        + "the platform provisions for it, but Maskinporten grants scopes per client registration, and a local "
        + "run cannot use the credentials Studio provisions - so these scopes have to be in place in two spots. "
        + "For the deployed app, select them in Studio under App settings, \"Velg scopes fra Maskinporten\" - "
        + "that needs an Ansattporten sign-in on behalf of the organization that owns the app, and takes effect "
        + "the next time the app is built and deployed, so do it before you deploy. For local runs, the client "
        + "you supply with studioctl app maskinporten set must already have them in Maskinporten. Scopes found:";

    private const string UnreadableScopes =
        "This app requests Maskinporten tokens, but none of the scopes it asks for are written as literals - "
        + "they come from variables, constants or configuration - so the upgrade cannot list them. Work them "
        + "out from the call sites yourself. They are still needed in both spots: select them in Studio under "
        + "App settings, \"Velg scopes fra Maskinporten\", for the deployed app, and make sure the client you "
        + "supply with studioctl app maskinporten set has them for local runs.";

    private const string IncompleteScopes =
        "This list covers the scopes named as literals in your code, configuration and process. A scope "
        + "passed as a variable or read from configuration, or one requested through a direct "
        + "IMaskinportenClient.GetAccessToken(..) call, is not listed - check those call sites yourself. The "
        + "altinn:serviceowner scopes are not listed either: Studio adds them to the provisioned client "
        + "automatically when a v9 app is built.";
}
