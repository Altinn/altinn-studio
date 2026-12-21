using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Altinn.Studio.Cli.Upgrade.Forms.ApiUses;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The APIs of eFormidling that v9 removed or changed in a way no migration changes. The client moved into
/// <c>Altinn.App.Core</c>, and v9 sends a shipment from the eFormidling service task of the process.
/// </summary>
internal static class RemovedEFormidlingApis
{
    private const string Shipment = "SendEFormidlingShipment";
    private const string ExtensionsNamespace = "Altinn.EFormidlingClient.Extensions";

    private static readonly IReadOnlySet<string> _legacyProvider = Names("IEFormidlingLegacyConfigurationProvider");
    private static readonly IReadOnlySet<string> _shipment = Names(Shipment);
    private static readonly IReadOnlySet<string> _enablement = Names("EnableEFormidling");

    /// <summary>
    /// <c>IEFormidlingService</c> is still there, but not the methods that take an <c>Instance</c>. Without the project
    /// only a call with one argument is found: a call with two looks the same with an instance as with the data accessor
    /// v9 takes. A declaration tells by the type of its first parameter. The changes to <c>IEFormidlingMetadata</c> and
    /// <c>IEFormidlingReceivers</c> are migrated.
    /// </summary>
    public static readonly RemovedApi ShipmentInterfaces = new(
        "v9.api.updateShipmentInterfaces",
        "eFormidling interfaces changed in v9. IEFormidlingLegacyConfigurationProvider is removed, and "
            + "IEFormidlingService.SendEFormidlingShipment no longer accepts just an Instance - the v9 method is "
            + "SendEFormidlingShipment(IInstanceDataAccessor, ValidAltinnEFormidlingConfiguration, CancellationToken), "
            + "driven by the eFormidling BPMN service task, and an implementation of the service also needs "
            + "GetEFormidlingShipmentStatus. Update or remove these implementations by hand. Usages found:",
        file =>
            (
                file.Semantics is { } semantics
                    ? LibraryTypes(file.Root, semantics, _legacyProvider)
                        .Concat(
                            LibraryCalls(
                                file.Root,
                                semantics,
                                _shipment,
                                test: method =>
                                    method.Parameters.Length > 0 && method.Parameters[0].Type.Name == "Instance"
                            )
                        )
                    : Types(file.Root, _legacyProvider).Concat(Calls(file.Root, Shipment, arguments: 1))
            )
                .Concat(MethodDeclarations(file.Root, Shipment, parameters: 1))
                .Concat(
                    !CSharpFileIndex.Of(file.Root).HasIdentifier(Shipment)
                        ? []
                        : from method in file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                        where
                            method.Identifier.Text == Shipment
                            && method.ParameterList.Parameters is [{ Type: var first }, _]
                            && Simple(first) == "Instance"
                            && first is IdentifierNameSyntax or QualifiedNameSyntax
                        select new ApiUse(method, Shipment)
                )
    )
    {
        ByMeaning = true,
    };

    /// <summary>The eFormidling service task of the process has the setting in v9.</summary>
    public static readonly RemovedApi Enablement = new(
        "v9.api.moveEnablement",
        "AppSettings.EnableEFormidling is removed in v9; the on/off gate now lives on the eFormidling BPMN "
            + "service task as <altinn:disabled>. Remove these code references. Usages found:",
        file =>
            file.Semantics is { } semantics
                ? LibraryMemberReferences(file.Root, semantics, _enablement)
                : MemberReferences(file.Root, _enablement)
    )
    {
        ByMeaning = true,
    };

    /// <summary>
    /// The namespace had extensions of <c>HttpClient</c> that took headers, and has no place to move to. Apps use them
    /// for clients that have nothing to do with eFormidling.
    /// </summary>
    public static readonly RemovedApi Extensions = new(
        "v9.api.removeExtensions",
        "Altinn.EFormidlingClient.Extensions is removed in v9 and has no replacement namespace. It held "
            + "HttpClientExtension - the GetAsync/PostAsync/PutAsync/DeleteAsync overloads taking a "
            + "Dictionary<string, string> of request headers - which is gone because the eFormidling client now "
            + "resolves its own authentication. Altinn.App.Core.Extensions.HttpClientExtension is a different "
            + "type with different overloads, not a drop-in substitute. If the app used these overloads for its "
            + "own HTTP calls, build the HttpRequestMessage directly, add the headers to it, and call "
            + "HttpClient.SendAsync. Update these files by hand:",
        file => Usings(file.Root, ExtensionsNamespace).Concat(Qualified(file.Root, ExtensionsNamespace))
    );

    private static readonly IReadOnlySet<string> _endpoints = Names(
        "GetCapabilities",
        "GetAllConversations",
        "GetConversationById",
        "GetConversationByMessageId",
        "GetAllMessageStatuses",
        "FindOutGoingMessages",
        "SubscribeeFormidling",
        "UnSubscribeeFormidling"
    );
    private static readonly IReadOnlySet<string> _endpointModels = Names(
        "Capabilities",
        "Capability",
        "Conversation",
        "CreateSubscription"
    );

    public static readonly RemovedApi Endpoints = new(
        "v9.api.replaceEndpoints",
        "These IEFormidlingClient members are removed in v9. The client keeps only what a shipment is made "
            + "of: CreateMessage, UploadAttachment, SendMessage and GetMessageStatusById. Call the "
            + "integrasjonspunkt's REST API directly if the app still needs the capability, conversation or "
            + "subscription endpoints:",
        file => Calls(file.Root, _endpoints).Concat(TypeReferences(file.Root, _endpointModels))
    );

    // The namespace of the models, as v9 has it and as v8 had it. The names in it are too common to find in a file that
    // does not use the namespace.
    private static readonly string[] _models =
    [
        "Altinn.App.Core.EFormidling.Models",
        "Altinn.Common.EFormidlingClient.Models",
    ];

    private static readonly IReadOnlySet<string> _nestedStatusTypes = Names("Content", "Sort", "Pageable");
    private static readonly IReadOnlySet<string> _arkivmeldingLists = Names(
        "Mappe",
        "Basisregistrering",
        "Dokumentbeskrivelse"
    );
    private static readonly IReadOnlySet<string> _dpf = Names("DPF");
    private static readonly IReadOnlySet<string> _arkivmelding = Names("Arkivmelding");
    private static readonly IReadOnlySet<string> _arkivmeldingMembers = Names("Sikkerhetsnivaa", "DPF");

    /// <summary>The types are in <c>Statuses</c> in v9, and the JSON is the same.</summary>
    public static readonly RemovedApi NestedStatusTypes = new(
        "v9.api.useNestedStatusTypes",
        "These eFormidling status models are now nested inside the Statuses class they describe: Content "
            + "is Statuses.Entry, Sort is Statuses.SortInfo, and Pageable is Statuses.PageInfo. Statuses "
            + "itself is unchanged, and so is the JSON on the wire. Qualify these usages:",
        file => Uses(file, _models) ? TypeReferences(file.Root, _nestedStatusTypes) : []
    );

    /// <summary>The Noark 5 schema has always let them repeat.</summary>
    public static readonly RemovedApi ArkivmeldingLists = new(
        "v9.api.useArkivmeldingLists",
        "Four arkivmelding properties are now lists, matching the Noark 5 schema, which has always "
            + "declared them as maxOccurs=\"unbounded\": Mappe.Basisregistrering, "
            + "Basisregistrering.Dokumentbeskrivelse, Basisregistrering.Korrespondansepart and "
            + "Dokumentbeskrivelse.Dokumentobjekt. Wrap the existing initialisers in a collection; "
            + "Basisregistrering also gained an optional Dokumentobjekt list for objects attached directly "
            + "to the registration. The elements of these types are now also emitted in the schema's "
            + "sequence rather than sorted by name, which needs nothing from you unless your app reads the "
            + "generated XML back. Apps that carry their own copy of these models are unaffected:",
        file => Uses(file, _models) ? TypeReferences(file.Root, _arkivmeldingLists) : []
    );

    private static readonly string[] _sbd =
    [
        "Altinn.App.Core.EFormidling.Models.SBD",
        "Altinn.Common.EFormidlingClient.Models.SBD",
    ];

    /// <summary>
    /// The Noark 5 <c>Arkivmelding</c> keeps its name, so the one of the business document is found by a member only it
    /// has.
    /// </summary>
    public static readonly RemovedApi DocumentTypes = new(
        "v9.api.renameDocumentTypes",
        "The Standard Business Document's Arkivmelding is now ArkivmeldingMetadata, and the DPF type it "
            + "refers to is now Dpf. The old name collided with the Noark 5 Arkivmelding in a sibling "
            + "namespace, which is unchanged. The JSON is unchanged too: the property is still called "
            + "Arkivmelding and still serializes to \"arkivmelding\". Rename these usages:",
        file =>
            Uses(file, _sbd)
                ? TypeReferences(file.Root, _dpf)
                    .Concat(InitializerMembers(file.Root, _arkivmelding, _arkivmeldingMembers))
                : []
    );

    private static readonly string[] _client = ["Altinn.Common.EFormidlingClient", "Altinn.EFormidlingClient"];

    /// <summary>
    /// The migration of the namespaces moves a using directive without an alias. The extensions are found by
    /// <see cref="Extensions"/>.
    /// </summary>
    public static readonly RemovedApi QualifiedNames = new(
        "v9.api.updateQualifiedNames",
        "These eFormidling client references survive the v9 namespace rewrite untouched, because it "
            + "only rewrites a plain 'using Altinn.Common.EFormidlingClient;'. An aliased directive "
            + "(using X = Altinn.Common.EFormidlingClient;), one written with global::, and a name written "
            + "out in full (Altinn.Common.EFormidlingClient.IEFormidlingClient) all have to be repointed by "
            + "hand. The namespaces moved to Altinn.App.Core.EFormidling - Interface for the client itself, "
            + "and Configuration, Models and Models.SBD for the rest:",
        file =>
            _client
                .SelectMany(@namespace => UnmovedUsings(file.Root, @namespace).Concat(Qualified(file.Root, @namespace)))
                .Where(use => !use.Symbol.Contains(ExtensionsNamespace, StringComparison.Ordinal))
    );

    // Whether a file imports one of the namespaces, or writes a name with it in front.
    private static bool Uses(ApiFile file, string[] namespaces) =>
        namespaces.Any(@namespace => Usings(file.Root, @namespace).Any() || Qualified(file.Root, @namespace).Any());
}
