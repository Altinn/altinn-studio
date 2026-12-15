namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>Stable identifiers for removed or changed v9 C# API checks.</summary>
internal enum ApiAction
{
    RemoveFields,
    ReplaceAuthorisation,
    UpdateRecipients,

    MoveEnablement,
    RemoveExtensions,
    RemoveStatusHandlers,
    RenameDocumentTypes,
    ReplaceEndpoints,
    UpdateQualifiedNames,
    UpdateShipmentInterfaces,
    UseArkivmeldingLists,
    UseNestedStatusTypes,

    PortAppEvents,
    RemoveEventReceiver,

    UpdateFeatureManagement,

    ReplaceResponseReflection,
    UseResponseSnapshot,

    CheckConditionalPackage,
    RemoveClientOverride,
    ReplaceTokenProvider,
    ResolveClientPackage,
    ReviewClientPackage,

    ReplaceFormatter,

    PortProcessEnd,
    PortTaskEvents,
    RemoveDataLockers,
    RemoveInternalHandlers,
    UpdateServiceTaskResults,

    GetCalculationConfig,
    ReplaceMetadataAccess,
    UpdateBinaryData,

    InjectAppInterfaces,
    InjectServiceInterfaces,

    ReplaceAppPaths,
}
