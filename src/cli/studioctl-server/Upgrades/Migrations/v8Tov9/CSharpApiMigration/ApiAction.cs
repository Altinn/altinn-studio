namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>Stable identifiers shared by removed API checks and their presentation.</summary>
internal sealed record ApiAction
{
    private ApiAction(string topic, string id) => (Topic, Id) = (topic, id);

    internal string Topic { get; }
    internal string Id { get; }

    public static ApiAction RemoveFields { get; } = new("Correspondence", "removeFields");
    public static ApiAction ReplaceAuthorisation { get; } = new("Correspondence", "replaceAuthorisation");
    public static ApiAction UpdateRecipients { get; } = new("Correspondence", "updateRecipients");

    public static ApiAction MoveEnablement { get; } = new("eFormidling", "moveEnablement");
    public static ApiAction RemoveExtensions { get; } = new("eFormidling", "removeExtensions");
    public static ApiAction RemoveStatusHandlers { get; } = new("eFormidling", "removeStatusHandlers");
    public static ApiAction RenameDocumentTypes { get; } = new("eFormidling", "renameDocumentTypes");
    public static ApiAction ReplaceEndpoints { get; } = new("eFormidling", "replaceEndpoints");
    public static ApiAction UpdateQualifiedNames { get; } = new("eFormidling", "updateQualifiedNames");
    public static ApiAction UpdateShipmentInterfaces { get; } = new("eFormidling", "updateShipmentInterfaces");
    public static ApiAction UseArkivmeldingLists { get; } = new("eFormidling", "useArkivmeldingLists");
    public static ApiAction UseNestedStatusTypes { get; } = new("eFormidling", "useNestedStatusTypes");

    public static ApiAction PortAppEvents { get; } = new("Events", "portAppEvents");
    public static ApiAction RemoveEventReceiver { get; } = new("Events", "removeEventReceiver");

    public static ApiAction UpdateFeatureManagement { get; } = new("Features", "updateFeatureManagement");

    public static ApiAction ReplaceResponseReflection { get; } = new("HTTP", "replaceResponseReflection");
    public static ApiAction UseResponseSnapshot { get; } = new("HTTP", "useResponseSnapshot");

    public static ApiAction CheckConditionalPackage { get; } = new("Maskinporten", "checkConditionalPackage");
    public static ApiAction RemoveClientOverride { get; } = new("Maskinporten", "removeClientOverride");
    public static ApiAction ReplaceTokenProvider { get; } = new("Maskinporten", "replaceTokenProvider");
    public static ApiAction ResolveClientPackage { get; } = new("Maskinporten", "resolveClientPackage");
    public static ApiAction ReviewClientPackage { get; } = new("Maskinporten", "reviewClientPackage");

    public static ApiAction ReplaceFormatter { get; } = new("PDF", "replaceFormatter");

    public static ApiAction PortProcessEnd { get; } = new("Process", "portProcessEnd");
    public static ApiAction PortTaskEvents { get; } = new("Process", "portTaskEvents");
    public static ApiAction RemoveDataLockers { get; } = new("Process", "removeDataLockers");
    public static ApiAction RemoveInternalHandlers { get; } = new("Process", "removeInternalHandlers");
    public static ApiAction UpdateServiceTaskResults { get; } = new("Process", "updateServiceTaskResults");

    public static ApiAction GetCalculationConfig { get; } = new("Resources", "getCalculationConfig");
    public static ApiAction ReplaceMetadataAccess { get; } = new("Resources", "replaceMetadataAccess");
    public static ApiAction UpdateBinaryData { get; } = new("Resources", "updateBinaryData");

    public static ApiAction InjectAppInterfaces { get; } = new("Services", "injectAppInterfaces");
    public static ApiAction InjectServiceInterfaces { get; } = new("Services", "injectServiceInterfaces");

    public static ApiAction ReplaceAppPaths { get; } = new("Settings", "replaceAppPaths");
}
