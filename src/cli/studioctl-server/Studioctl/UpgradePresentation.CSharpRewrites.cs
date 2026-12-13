using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static IEnumerable<UpgradeMessage> CSharpRewriteMessages(UpgradeFinding finding, string? checkoutRoot)
    {
        if (finding.Code.StartsWith("csharp.rewrite.preview.", StringComparison.Ordinal))
        {
            foreach (var message in PreviewMessages(finding))
                yield return message;
            yield break;
        }

        if (finding.Detail is NamespaceMove move)
        {
            foreach (var site in finding.Evidence)
                yield return new UpgradeMessage(
                    $"Namespace migrated in {CheckoutFile(checkoutRoot, site.Path)}: {move.Previous} -> {move.Replacement}",
                    Status(finding)
                );
            yield break;
        }

        var summary = CSharpRewriteSummary(finding);
        if (summary is not null)
            yield return new UpgradeMessage(summary, Status(finding));

        if (finding.Detail is CSharpSites sites)
        {
            var status = summary is null ? Status(finding) : UpgradeMessageStatus.Warning;
            foreach (var site in sites.Items)
                yield return new UpgradeMessage(CSharpSiteText(finding.Code, site), status);
        }
        else if (summary is null)
            throw new InvalidDataException($"Unknown C# rewrite decision {finding.Code}.");
    }

    private static string Location(CSharpLocation location) => Location(location.RelativePath, location.Line);

    private static string? CSharpRewriteSummary(UpgradeFinding finding) =>
        finding.Code switch
        {
            "csharp.noGlobalUsings" => "The project file declares no global usings",
            "csharp.noRedundantUsings" => "No using directive duplicates the project's global usings",
            "csharp.asciiEdits" =>
                $"Limited C# edits to ASCII in {finding.Evidence.Count} file(s) with a legacy encoding.",
            "v9.csharp.encoding" =>
                "Save the listed files as UTF-8 and rerun the upgrade. Their C# rewrites and API checks were skipped. Files: "
                    + string.Join(", ", finding.Evidence.Select(e => AppPaths.ProjectRelative(e.Path))),
            "csharp.rewrite.scenariosNotChecked" => "Not checked without the app's v8 compilation",
            "csharp.rewrite.noMatchingSources" => $"No C# files matched {finding.Subject}",
            "csharp.rewrite.namespaceAbsent" => $"Old namespace '{finding.Subject}' not found in matching files",
            "csharp.rewrite.removeUnusedFormatter" when finding.Detail is RemovedFormatter removal => removal
                .Registrations
                .Count == 0
                ? $"Deleted {removal.RelativePath}: {finding.Subject} was never registered, so it never ran"
                : $"Deleted {removal.RelativePath}: {finding.Subject} returned the layout settings unchanged. "
                    + "Also removed its registration in "
                    + string.Join(", ", removal.Registrations.Select(Location)),
            "csharp.rewrite.readMetadataProperties" =>
                "Migrated IAppMetadata reads to the v9 properties, since the app files are in memory: GetApplicationMetadata() "
                    + "is ApplicationMetadata, GetApplicationXACMLPolicy() is XacmlPolicy and GetApplicationBPMNProcess() is "
                    + "ProcessDefinition. A method whose only await was one of these still compiles; remove its async keyword "
                    + "when you touch it next. Rewrites:",
            "csharp.rewrite.reviewUnawaitedMetadata" =>
                "These IAppMetadata calls are not awaited where they are made, so they were left alone. They still work "
                    + "in v9 as obsolete methods that return the property; read the property instead when you touch them next:",
            "csharp.rewrite.renameDataTypeArguments" =>
                "The IAppResources methods GetModelJsonSchema, GetXsdSchema and GetPrefillJson name their parameter "
                    + "dataTypeId in v9. Calls that passed it by its old name now pass dataTypeId:",
            "csharp.rewrite.removeAsyncSuffix" =>
                "Removed the Async suffix from SDK method names that v9 renamed. Rewrites:",
            "csharp.rewrite.checkAsyncSuffix" =>
                "These occurrences could not be verified without a compilation - if one calls the SDK, drop "
                    + "the Async suffix by hand (for example GetSecretAsync -> GetSecret); if it is the app's "
                    + "own, a .NET or a third-party method, leave it alone:",
            "csharp.rewrite.correctSpelling" =>
                "Renamed misspelled SDK APIs to their v9 US English spellings. Only C# names changed - "
                    + "routes and JSON keys are unaffected. Rewrites:",
            "csharp.rewrite.checkSpelling" =>
                "These occurrences of renamed SDK names could not be verified without a compilation - "
                    + "if one refers to the SDK, apply the US English spelling by hand (for example "
                    + "Organisation -> Organization, Analyse -> Analyze); if it is the app's own symbol, "
                    + "leave it alone:",
            "csharp.rewrite.replaceTextService" =>
                "Migrated the removed IText interface to IAppResources.GetTexts(org, app, language) - the same "
                    + "method IText.GetText(org, app, language) exposed, under its v9 name. Rewrites:",
            "csharp.rewrite.portTextService" =>
                "IText and TextClient are removed in v9 and could not be migrated automatically. Inject "
                    + "IAppResources instead and call GetTexts(org, app, language):",
            "csharp.rewrite.moveValidationTextKey" =>
                "The v9 form shows a validation issue's Description as text instead of looking it up as a text key. "
                    + "Descriptions set to one of the app's text keys now set CustomTextKey:",
            "csharp.rewrite.removeValidationDescription" =>
                "These validation issues set Description to the same value as CustomTextKey. v9 only uses CustomTextKey for "
                    + "the message, and the framework sets Description from it, so Description was removed:",
            "csharp.rewrite.reviewValidationDescription" =>
                "These validation issues set both Description and CustomTextKey. v9 only uses CustomTextKey for the message, "
                    + "and the framework sets Description from it. Remove Description:",
            "csharp.rewrite.removeDescriptionArgument" =>
                "These CreateValidationIssue calls pass the same description as textKey. v9 only uses textKey for the "
                    + "message, and the framework sets the description from it, so the description argument was removed:",
            "csharp.rewrite.reviewDescriptionArgument" =>
                "These CreateValidationIssue calls pass both textKey and description. v9 only uses textKey for the message, "
                    + "and the framework sets the description from it. Remove the description argument:",
            "csharp.rewrite.replaceHttpResponse" =>
                "Migrated PlatformHttpException to its v9 shape. The constructor now takes a status code; where "
                    + "the response body and headers matter, switch the call site to the asynchronous "
                    + "PlatformHttpException.Create(response), which captures them. Rewrites:",
            "csharp.rewrite.reviewHttpResponse" =>
                "These PlatformHttpException constructor calls could not be rewritten - the response argument's "
                    + "type is not determinable from syntax, and a wrong guess would not compile:",
            "csharp.rewrite.replaceCorrespondence" =>
                "Migrated removed Correspondence APIs. Each rewrite is listed below - review them, especially any "
                    + "line noting a discarded argument, since the argument expression is no longer evaluated:",
            "csharp.rewrite.reviewCorrespondence" =>
                "These `WithData` call sites could not be rewritten automatically - the removed "
                    + "ReadOnlyMemory<byte> overload and the surviving Stream overload share a name and an arity, "
                    + "so rewriting blindly could break working code:",
            _ when finding.Code.StartsWith("csharp.rewrite.notifications.", StringComparison.Ordinal) =>
                NotificationSummary(finding.Code),
            _ when finding.Detail is SignatureDecision signature => SignatureText(finding.Code, signature),
            _ => null,
        };

    private static string CSharpSiteText(string code, CSharpSite site)
    {
        const string unverified = " (unverified: the app could not be compiled)";
        var location = Location(site.Location);
        if (site is ValidationIssueCall call)
            return call.Verified ? location : location + unverified;
        if (code is "csharp.rewrite.removeValidationDescription" or "csharp.rewrite.reviewValidationDescription")
            return location;

        var text = site switch
        {
            _ when code.StartsWith("csharp.rewrite.registration.", StringComparison.Ordinal) => RegistrationText(
                code,
                site.Symbol
            ),
            RenamedSymbol rename => $"{rename.Symbol} -> {rename.Replacement}",
            MetadataRead { Property: null } read => $"{read.Receiver}.{read.Symbol}()",
            MetadataRead read => $"{read.Receiver}.{read.Symbol}() -> {read.Receiver}.{read.Property}",
            ParameterRename argument =>
                $"{argument.Symbol}({argument.Previous}:) -> {argument.Symbol}({argument.Replacement}:)",
            AddedHiddenDataArgument added => $"added evaluateRemoveWhenHidden: false to {added.Symbol}",
            UnverifiedAsyncName name => name.Symbol
                + (name.NeedsHiddenDataArgument ? " (also pass evaluateRemoveWhenHidden: false)" : ""),
            _ when code == "csharp.rewrite.replaceSyncRemoveHiddenData" =>
                "the synchronous LayoutEvaluator.RemoveHiddenData(state, rowRemovalOption) was "
                    + "removed - await LayoutEvaluator.RemoveHiddenData(state, rowRemovalOption, "
                    + "evaluateRemoveWhenHidden: false) instead",
            _ when code is "csharp.rewrite.checkSpelling" or "csharp.rewrite.notifications.removeReferences" =>
                site.Symbol,
            BlockedNotification blocked => NotificationReason(blocked.Reason),
            _ when code
                    is "csharp.rewrite.notifications.checkMessage"
                        or "csharp.rewrite.notifications.checkChannels" => $"was catch ({site.Symbol})",
            TextMethodRename method => $".{method.Symbol}(..) -> .{method.Replacement}(..)",
            TextServiceReference { ImplementsInterface: true } implementation =>
                $"{implementation.Symbol} - implements IText directly. Port it to implement "
                    + "IAppResources instead, or delete it and inject IAppResources where IText was used.",
            TextServiceReference => "TextClient referenced directly - inject IAppResources instead.",
            ValidationTextKey key => $"Description = \"{key.Previous}\" -> CustomTextKey"
                + (key.Previous == key.TextKey ? "" : $" = \"{key.TextKey}\"")
                + (key.Verified ? "" : unverified),
            HttpFactoryRename factory => $"{factory.Symbol}(..) -> {factory.Replacement}(..)",
            _ when code == "csharp.rewrite.replaceHttpResponse" =>
                "new PlatformHttpException(..) now takes a status code instead of a response",
            _ when code == "csharp.rewrite.reviewHttpResponse" => "new PlatformHttpException(..) - could not "
                + "determine the response argument's type. Use await PlatformHttpException.Create("
                + "response, message) to capture the whole response, or new PlatformHttpException("
                + "statusCode, message) when a status code is all you need.",
            RemovedBuilderCall removed => (
                removed.Standalone
                    ? $"removed the no-op statement `{removed.Symbol}(..)`"
                    : $"removed the no-op builder call `.{removed.Symbol}(..)`"
            )
                + (
                    removed.DiscardsCall
                        ? " - NOTE: the discarded argument contained a call, which is no longer evaluated"
                        : ""
                ),
            CorrespondenceData { IsMemory: true } data =>
                $"`WithData({data.Expression})` - WithData(ReadOnlyMemory<byte>) is removed and this argument is a "
                    + "ReadOnlyMemory/Memory value, which cannot be wrapped in a MemoryStream directly. "
                    + "Pass a Stream instead, or wrap as `new MemoryStream(x.ToArray())` (copies the payload).",
            CorrespondenceData data =>
                $"`WithData({data.Expression})` - WithData(ReadOnlyMemory<byte>) is removed. If this argument is a byte payload, wrap it "
                    + "as `new MemoryStream(..)`; if it is already a Stream, nothing needs to change. Its type "
                    + "could not be determined here.",
            CorrespondenceEdit edit => CorrespondenceText(edit),
            RemovedDataWrite write =>
                "removed the unlock, write and lock of the data element being read in ProcessDataRead. "
                    + "v9 refuses them while the workflow engine processes the instance, as when it renders the payment receipt. "
                    + "Changes the method makes to the form data are still shown, but no longer saved."
                    + (
                        write.WroteType
                            ? " The removed write passed a type instead of the data, so it failed in v8 too."
                            : ""
                    ),
            _ => throw new InvalidDataException($"Unknown C# site for {code}."),
        };
        return $"{location}: {text}";
    }

    private static string CorrespondenceText(CorrespondenceEdit edit) =>
        edit.Change switch
        {
            CorrespondenceChange.WrapBytePayload => "wrapped the byte payload passed to `WithData` in a `MemoryStream`",
            CorrespondenceChange.UseDefaultAuthentication =>
                "replaced `CorrespondenceAuthorisation.Maskinporten` with `CorrespondenceAuthenticationMethod.Default()` "
                    + "in the payload constructor - NOTE: Default() also requests "
                    + "altinn:serviceowner/instances.read and altinn:serviceowner/instances.write, so the "
                    + "Maskinporten client needs those scopes",
            CorrespondenceChange.WrapTokenFactory =>
                "wrapped the token factory in `CorrespondenceAuthenticationMethod.Custom(..)` in the payload constructor",
            CorrespondenceChange.RemoveInitializer => $"removed the no-op initializer `{edit.Symbol}`",
            CorrespondenceChange.CollectRecipients => $"changed `{edit.Symbol}` to the `CustomRecipients` list",
            CorrespondenceChange.RenameSenderStep =>
                $"renamed `{edit.Symbol}` to `ICorrespondenceRequestBuilderSendersReference`",
            _ => throw new InvalidDataException("Unknown correspondence change."),
        };
}
