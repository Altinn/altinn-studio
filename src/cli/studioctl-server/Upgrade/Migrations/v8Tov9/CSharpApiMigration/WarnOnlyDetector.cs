namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Each detector reports one summary finding per action followed by one warning finding per usage,
/// keeping the local CLI order and deduplicated source evidence.
/// </summary>
internal static class WarnOnlyDetector
{
    public static MigrationResult Report(ApiAction action, IEnumerable<CSharpApiMatch> matches) =>
        Build(action, matches, manual: true);

    /// <summary>The matched usages still work, so they do not require manual follow-up.</summary>
    public static MigrationResult Advise(ApiAction action, IEnumerable<CSharpApiMatch> matches) =>
        Build(action, matches, manual: false);

    private static MigrationResult Build(ApiAction action, IEnumerable<CSharpApiMatch> matches, bool manual)
    {
        var sites = matches.Distinct().ToArray();
        if (sites.Length == 0)
            return new MigrationResult();

        var name = action.ToString();
        var code = $"v9.api.{char.ToLowerInvariant(name[0])}{name[1..]}";

        // Different local calls can map to one source site. Only the original location and
        // the API symbol belong in durable evidence.
        var evidence = sites
            .Select(static match => match.Site.Evidence(match.Symbol))
            .Distinct()
            .OrderBy(static site => site.Path, StringComparer.Ordinal)
            .ThenBy(static site => site.Line)
            .ThenBy(static site => site.Symbol, StringComparer.Ordinal)
            .ToArray();

        var findings = new List<UpgradeFinding>(sites.Length + 1)
        {
            manual
                ? UpgradeFinding.Manual(code, Summary(action), evidence)
                : UpgradeFinding.Warning(code, Summary(action), evidence),
        };

        // Multiple calls on one line can differ only by a local argument. Keep their previous
        // display order without letting the rendered label decide the identity of the evidence.
        foreach (
            var site in sites
                .Select(static match => (match.Site, match.Symbol, Display: match.DisplaySymbol ?? match.Symbol))
                .OrderBy(static item => item.Site.RelativePath, StringComparer.Ordinal)
                .ThenBy(static item => item.Site.Line)
                .ThenBy(static item => item.Display, StringComparer.Ordinal)
        )
        {
            findings.Add(
                UpgradeFinding.Warning(code, $"{site.Site.Format()}: {site.Display}", [site.Site.Evidence(site.Symbol)])
            );
        }

        return new MigrationResult(findings: findings);
    }

    /// <summary>Keep distinct actions separate even when a detector reports several under one topic.</summary>
    public static MigrationResult Combine(params MigrationResult[] results) =>
        new(findings: [.. results.SelectMany(static result => result.Findings)]);

    private static string Summary(ApiAction action) =>
        action switch
        {
            ApiAction.RemoveFields =>
                "These Correspondence fields are removed in v9 because the Correspondence API no longer accepts them. The "
                    + "removed builder methods were already no-ops that discarded the value, so deleting the calls changes no "
                    + "request: drop WithSender (the sender is derived from the Resource Registry via resourceId), "
                    + "WithAllowSystemDeleteAfter, WithRequestedSendTime and WithDataLocationType, and stop setting Sender, "
                    + "AllowSystemDeleteAfter, RequestedSendTime and DataLocationType. The CorrespondenceDataLocationType enum "
                    + "goes with them, as does the ICorrespondenceRequestBuilderSender step interface - WithResourceId now "
                    + "returns ICorrespondenceRequestBuilderSendersReference. If you READ one of these instead of setting it, "
                    + "the story is different: GetCorrespondenceStatusResponse.AllowSystemDeleteAfter and "
                    + "CorrespondenceNotificationOrderResponse.RequestedSendTime are gone from the response with no "
                    + "replacement, so that information is no longer available and the feature using it has to go. Usages found:",
            ApiAction.ReplaceAuthorisation =>
                "The legacy Correspondence authorisation model is removed in v9. Replace the CorrespondenceAuthorisation "
                    + "enum and the SendCorrespondencePayload/GetCorrespondenceStatusPayload overloads taking "
                    + "CorrespondenceAuthorisation or Func<Task<JwtToken>> with CorrespondenceAuthenticationMethod: "
                    + "CorrespondenceAuthenticationMethod.Default() for a service owner token, or "
                    + "CorrespondenceAuthenticationMethod.Custom(factory) to supply your own. Note that Default() requests "
                    + "altinn:serviceowner/instances.read and altinn:serviceowner/instances.write in addition to the scopes the "
                    + "legacy Maskinporten path requested, so your Maskinporten client must have them. A payload constructed with an "
                    + "authentication value held in a variable is listed too, since it cannot be typed without compiling - if it "
                    + "is already a CorrespondenceAuthenticationMethod, nothing needs to change. Usages found:",
            ApiAction.UpdateRecipients =>
                "The Correspondence notification recipient-override API changed in v9. Notifications now carry a list: "
                    + "CorrespondenceNotification.CustomRecipients replaces the singular CustomRecipient, and "
                    + "CorrespondenceNotificationRecipientWrapper plus CustomNotificationRecipients are gone (the API honored "
                    + "only that list's first entry). Set recipients with WithRecipientOverride(recipient), which now accumulates "
                    + "and can be chained, WithRecipientOverrides(recipients) for several at once, or "
                    + "WithRecipientOverrideIfConfigured(recipient) to skip a null. Build each recipient with "
                    + "WithOrganizationNumber/WithNationalIdentityNumber/WithEmailAddress/WithMobileNumber, or "
                    + "WithOrganisationOrPersonIdentifier for a 1:1 swap of the OrganisationOrPersonIdentifier overload. The "
                    + "string overload has no direct replacement - it used to parse the value and convert a FormatException into "
                    + "CorrespondenceArgumentException, so call OrganisationOrPersonIdentifier.Parse yourself and handle its "
                    + "exceptions. The override builder is otherwise unchanged; only WithRecipientToOverride and "
                    + "WithCorrespondenceNotificationRecipients were removed from it. Note that these recipients SUPPLEMENT the "
                    + "correspondence recipient's registered contact information rather than replacing it, despite the naming - "
                    + "set WithOverrideRegisteredContactInformation(true) if you need only them. IsReserved moves to a DIFFERENT "
                    + "object: use IgnoreReservation on the correspondence request, not on the notification recipient. "
                    + "Usages found:",

            ApiAction.MoveEnablement =>
                "AppSettings.EnableEFormidling is removed in v9; the on/off gate now lives on the eFormidling BPMN "
                    + "service task as <altinn:disabled>. Remove these code references. Usages found:",
            ApiAction.RemoveExtensions =>
                "Altinn.EFormidlingClient.Extensions is removed in v9 and has no replacement namespace. It held "
                    + "HttpClientExtension - the GetAsync/PostAsync/PutAsync/DeleteAsync overloads taking a "
                    + "Dictionary<string, string> of request headers - which is gone because the eFormidling client now "
                    + "resolves its own authentication. Altinn.App.Core.Extensions.HttpClientExtension is a different "
                    + "type with different overloads, not a drop-in substitute. If the app used these overloads for its "
                    + "own HTTP calls, build the HttpRequestMessage directly, add the headers to it, and call "
                    + "HttpClient.SendAsync. Update these files by hand:",
            ApiAction.RemoveStatusHandlers => "The eFormidling status check handlers are removed in v9: naming either "
                + "EformidlingStatusCheckEventHandler or EformidlingStatusCheckEventHandler2 fails to compile. Nothing "
                + "needs to take their place - the v9 eFormidling service task waits for the delivery confirmation "
                + "itself, polling the integration point and advancing the process only once delivery is confirmed, so "
                + "there is no status check left to register. They are not replaced by the Maskinporten client either. "
                + "Remove these references and any DI registration of the handlers; eFormidling itself is registered "
                + "with services.AddEFormidling().WithMetadata<T>(). Usages found:",
            ApiAction.RenameDocumentTypes =>
                "The Standard Business Document's Arkivmelding is now ArkivmeldingMetadata, and the DPF type it "
                    + "refers to is now Dpf. The old name collided with the Noark 5 Arkivmelding in a sibling "
                    + "namespace, which is unchanged. The JSON is unchanged too: the property is still called "
                    + "Arkivmelding and still serializes to \"arkivmelding\". Rename these usages:",
            ApiAction.ReplaceEndpoints =>
                "These IEFormidlingClient members are removed in v9. The client keeps only what a shipment is made "
                    + "of: CreateMessage, UploadAttachment, SendMessage and GetMessageStatusById. Call the "
                    + "integrasjonspunkt's REST API directly if the app still needs the capability, conversation or "
                    + "subscription endpoints:",
            ApiAction.UpdateQualifiedNames =>
                "These eFormidling client references survive the v9 namespace rewrite untouched, because it "
                    + "only rewrites a plain 'using Altinn.Common.EFormidlingClient;'. An aliased directive "
                    + "(using X = Altinn.Common.EFormidlingClient;), one written with global::, and a name written "
                    + "out in full (Altinn.Common.EFormidlingClient.IEFormidlingClient) all have to be repointed by "
                    + "hand. The namespaces moved to Altinn.App.Core.EFormidling - Interface for the client itself, "
                    + "and Configuration, Models and Models.SBD for the rest:",
            ApiAction.UpdateShipmentInterfaces =>
                "eFormidling interfaces changed in v9. IEFormidlingLegacyConfigurationProvider is removed, and "
                    + "IEFormidlingService.SendEFormidlingShipment no longer accepts just an Instance - the v9 method is "
                    + "SendEFormidlingShipment(IInstanceDataAccessor, ValidAltinnEFormidlingConfiguration, CancellationToken), "
                    + "driven by the eFormidling BPMN service task, and an implementation of the service also needs "
                    + "GetEFormidlingShipmentStatus. Update or remove these implementations by hand. Usages found:",
            ApiAction.UseArkivmeldingLists =>
                "Four arkivmelding properties are now lists, matching the Noark 5 schema, which has always "
                    + "declared them as maxOccurs=\"unbounded\": Mappe.Basisregistrering, "
                    + "Basisregistrering.Dokumentbeskrivelse, Basisregistrering.Korrespondansepart and "
                    + "Dokumentbeskrivelse.Dokumentobjekt. Wrap the existing initialisers in a collection; "
                    + "Basisregistrering also gained an optional Dokumentobjekt list for objects attached directly "
                    + "to the registration. The elements of these types are now also emitted in the schema's "
                    + "sequence rather than sorted by name, which needs nothing from you unless your app reads the "
                    + "generated XML back. Apps that carry their own copy of these models are unaffected:",
            ApiAction.UseNestedStatusTypes =>
                "These eFormidling status models are now nested inside the Statuses class they describe: Content "
                    + "is Statuses.Entry, Sort is Statuses.SortInfo, and Pageable is Statuses.PageInfo. Statuses "
                    + "itself is unchanged, and so is the JSON on the wire. Qualify these usages:",

            ApiAction.PortAppEvents =>
                "The removed IAppEvents interface or its DefaultAppEvents implementation is used by this app. Version 9 "
                    + "never calls it. Move what OnEndAppEvent does to an IOnProcessEndedHandler "
                    + "(Altinn.App.Core.Features.Process). Register only one, make it idempotent, and use "
                    + "context.InstanceDataMutator instead of IDataClient/IInstanceClient. The handler runs after the ended "
                    + "process is saved, so it cannot stop the process from ending. A check that must stop it becomes "
                    + "validation on the task before the end event when the user can correct what it finds. Otherwise it "
                    + "goes in that task's IOnTaskEndingHandler, or its IOnTaskAbandoningHandler when a rejection ends the "
                    + "process. They run on every such exit from the task, also when the process goes on to another task. "
                    + "The libraries delete autoDeleteOnProcessEnd data types themselves. Delete OnStartAppEvent, which "
                    + "version 8 never called. Usages found:",
            ApiAction.RemoveEventReceiver =>
                "The Altinn Events receive stack is removed in v9 with no replacement: the app no longer exposes "
                    + "/api/v1/eventsreceiver, so IEventHandler implementations are never invoked, and "
                    + "IEventsSubscription/IEventSecretCodeProvider have nothing to subscribe or validate for. If the app "
                    + "subscribed to its own events as a timer (the pattern the eFormidling reminder loop used), move that "
                    + "logic into a BPMN service task - the workflow engine can now wait durably and re-poll on its own "
                    + "schedule. Inbound events from other systems need an endpoint the app owns (for example a custom "
                    + "controller) designed for that purpose. Publishing app events through IEventsClient still works and is "
                    + "not affected. Remove these usages and their DI registrations, or port them by hand:",

            ApiAction.UpdateFeatureManagement =>
                "The app libraries no longer reference Microsoft.FeatureManagement or register IFeatureManager in v9; the "
                    + "flags in the FeatureManagement section of appsettings.json are read by the libraries themselves. Where "
                    + "the app only checks a flag, inject IFrontendFeatures and call IsEnabled(name) - it is synchronous. Where "
                    + "the app needs the package itself, add Microsoft.FeatureManagement.AspNetCore to the project and call "
                    + "services.AddFeatureManagement() in Program.cs. Usages found:",

            ApiAction.ReplaceResponseReflection =>
                "This app reaches PlatformHttpException.Response by reflection and casts it to HttpResponseMessage. "
                    + "In v9 Response is a PlatformHttpResponse snapshot, so that cast yields null and the code silently "
                    + "takes its fallback path - it still compiles and no test will fail unless it covers this path. "
                    + "Replace the reflection with a direct read of ex.StatusCode (or ex.Response.StatusCode). Found at:",
            ApiAction.UseResponseSnapshot =>
                "PlatformHttpException.Response is a PlatformHttpResponse snapshot in v9, not a live "
                    + "HttpResponseMessage. Response.StatusCode is unchanged, but Content is now a string (the body, "
                    + "already read and capped at 16 KB) instead of HttpContent, and Headers is now a read-only "
                    + "dictionary instead of HttpResponseHeaders. Review these uses:",

            ApiAction.CheckConditionalPackage =>
                "This app declares the external Altinn.ApiClients.Maskinporten package behind an MSBuild condition, so "
                    + "only some builds get it - while the code using it below is compiled unconditionally. v9 no longer "
                    + "supplies the package transitively, so every build that does not match the condition now fails. Either "
                    + "declare the reference unconditionally, or migrate to the built-in IMaskinportenClient, which every v9 "
                    + "app already has and which Studio configures automatically when the app is deployed. Usages found:",
            ApiAction.RemoveClientOverride =>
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
            ApiAction.ReplaceTokenProvider =>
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
            ApiAction.ResolveClientPackage =>
                "This app uses the external Altinn.ApiClients.Maskinporten package, which v8 supplied transitively "
                    + "through Altinn.App.Core. v9 no longer depends on it, so these files will not compile as-is. Either "
                    + "declare the package explicitly in App.csproj (<PackageReference Include=\"Altinn.ApiClients.Maskinporten\" "
                    + "Version=\"...\" />), or migrate to the built-in IMaskinportenClient, which every v9 app already has "
                    + "and which Studio configures automatically when the app is deployed. Usages found:",
            ApiAction.ReviewClientPackage =>
                "This app declares its own Altinn.ApiClients.Maskinporten package reference, so the code below keeps "
                    + "working in v9 - no action is required. Worth knowing: every v9 app now has a built-in "
                    + "IMaskinportenClient, configured automatically when the app is deployed from Studio, so the external "
                    + "package is a second set of credentials to maintain and rotate. Migrating to the built-in client "
                    + "(GetAccessToken/GetAltinnExchangedToken, or UseMaskinportenAuthorization on an HttpClient "
                    + "registration) lets you retire your own client registration and key. Usages found:",

            ApiAction.ReplaceFormatter =>
                "IPdfFormatter is removed in v9, so this code no longer compiles. Leave pages or components out of "
                    + "the PDF with excludeFromPdf in the task's Settings.json, or, for conditional logic, use a PDF service "
                    + $"task with a custom layout (pdfLayoutName, see {V9MigrationDocs.Pdf}). Then delete the class and its "
                    + "DI registration. Usages found:",

            ApiAction.PortProcessEnd =>
                "The removed IProcessEnd interface is used by this app and must be ported by hand. Replace it with "
                    + "IOnProcessEndedHandler in Altinn.App.Core.Features.Process, which runs after the ended process is saved, "
                    + "however the process ended. Move the logic into Execute(context); read and "
                    + "write instance data via context.InstanceDataMutator instead of IDataClient/IInstanceClient (the Instance "
                    + "object and events list are no longer passed in, and there is no HttpContext); return a HandlerResult "
                    + "(Success/FailedRetryable/FailedPermanent); register only one IOnProcessEndedHandler; "
                    + "and make the handler idempotent, as the workflow engine may retry it. "
                    + "Remember to update the matching DI registration. Usages found:",
            ApiAction.PortTaskEvents =>
                "Removed process task event interfaces (IProcessTaskStart/IProcessTaskEnd/IProcessTaskAbandon/ITaskEvents) "
                    + "are used by this app and must be ported by hand. Replace them with the task lifecycle handlers in "
                    + "Altinn.App.Core.Features.Process (IOnTaskStartingHandler/IOnTaskEndingHandler/IOnTaskAbandoningHandler): "
                    + "split the logic into ShouldRunForTask(taskId) and Execute(context); read and write instance data via "
                    + "context.InstanceDataMutator (the Instance object and prefill dictionary are no longer passed in); return "
                    + "a HandlerResult (Success/FailedRetryable/FailedPermanent); and make handlers idempotent, as the workflow "
                    + "engine may retry them. Remember to update the matching DI registrations. Usages found:",
            ApiAction.RemoveDataLockers =>
                "This app references the types that locked a task's data when the task ended and unlocked it when the "
                    + "task started. v9 does neither, and nothing replaces the types: the data type's taskIds in "
                    + "applicationmetadata.json decide in which tasks its data can change. Remove the code that uses them. "
                    + "References found:",
            ApiAction.RemoveInternalHandlers =>
                "This app references internal in-process engine handler types that were removed in v9 (the in-process "
                    + "process orchestration was replaced by the external workflow engine's command pipeline). These were "
                    + "never part of the supported app API and have no drop-in replacement; rework the logic against the "
                    + "supported task lifecycle handlers in Altinn.App.Core.Features.Process. References found:",
            ApiAction.UpdateServiceTaskResults =>
                "The ServiceTaskResult API changed in v9. The ServiceTaskErrorHandling record and "
                    + "ServiceTaskErrorStrategy enum are removed, along with the ServiceTaskSuccessResult and "
                    + "ServiceTaskFailedResult types (declare ServiceTaskResult instead) and the Failed(...)/"
                    + "FailedAbortProcessNext()/FailedContinueProcessNext(...) factories. Rebuild the result using "
                    + "ServiceTaskResult.FailedRetryable(message) (transient failure the engine should retry), "
                    + "FailedPermanent(message) (give up), or EndTask(action) (succeed and advance the process). "
                    + "For an external outcome that has not arrived yet, use a stage that returns Defer, or an ExternalStage. "
                    + "Call sites found:",

            ApiAction.GetCalculationConfig =>
                "IAppResources.GetCalculationConfiguration(dataTypeId) is removed in v9. Use "
                    + "GetCalculationConfig(dataTypeId), which returns a CalculationConfig whose Calculations is the list of "
                    + "field and expression items from calculation.json, or null when the data type has no such file. It "
                    + "throws when the file is invalid, where the old method returned its text. Call sites found:",
            ApiAction.ReplaceMetadataAccess =>
                "IAppResources.GetApplication()/GetApplicationXACMLPolicy()/GetApplicationBPMNProcess() are removed "
                    + "in v9. Use IAppMetadata.GetApplicationMetadata()/GetApplicationXACMLPolicy()/GetApplicationBPMNProcess() "
                    + "instead - inject IAppMetadata alongside (or instead of) IAppResources, and await the call; making the "
                    + "enclosing method async is a judgment call the upgrade leaves to you. Call sites found:",
            ApiAction.UpdateBinaryData =>
                "The IDataClient.UpdateBinaryData overloads taking an HttpRequest and separate org/app strings are "
                    + "removed in v9. Use UpdateBinaryData(InstanceIdentifier, contentType, filename, dataGuid, stream) "
                    + "instead: pass new InstanceIdentifier(instanceOwnerPartyId, instanceGuid), Request.ContentType, a "
                    + "filename (the old overload read one from the request's Content-Disposition header - decide whether "
                    + "this call site needs one), and Request.Body as the stream. Call sites found:",

            ApiAction.InjectAppInterfaces =>
                "The FrontendFeatures and Altinn.App.Core.Internal.Language.ApplicationLanguage classes are internal in v9. "
                    + "Inject IFrontendFeatures or IApplicationLanguage instead; code that wrapped one of the classes to change "
                    + "its result can wrap the registered service through the container. Usages found:",
            ApiAction.InjectServiceInterfaces =>
                "These Altinn.App service classes are internal in v9. Inject the interface named next to each usage "
                    + "instead; code that constructed the class or declared a field or parameter with it as the type must "
                    + "use the interface from the container. A class listed without an interface has no app-facing "
                    + "replacement. Usages found:",

            ApiAction.ReplaceAppPaths =>
                "AppSettings.AppBasePath, the AppSettings folder and file name settings (ConfigurationFolder, OptionsFolder, "
                    + "UiFolder, ModelsFolder, TextFolder, ProcessFolder, AuthorizationFolder and the *FileName settings) and "
                    + "the JSON_SCHEMA_FILENAME, VALIDATION_CONFIG_FILENAME and CALCULATION_CONFIG_FILENAME constants are "
                    + "removed in v9. The app files are read from the content root of the host in the folder layout Studio "
                    + "creates, so code that built paths from these settings should read the files through IAppMetadata and "
                    + "IAppResources instead, or use the fixed relative path (config/, models/, options/, ui/). Usages found:",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown removed API action."),
        };
}
