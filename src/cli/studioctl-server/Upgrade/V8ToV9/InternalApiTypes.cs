namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The controllers of <c>Altinn.App.Api</c>, and the types that serve their endpoints, that were public in v8 and that
/// an app cannot name in v9.
/// </summary>
internal static class InternalApiTypes
{
    private static readonly (string Namespace, string[] Names)[] _types =
    [
        (
            "Altinn.App.Api.Controllers",
            [
                "ActionsController",
                "ApplicationLanguageController",
                "ApplicationMetadataController",
                "ApplicationSettingsController",
                "AuthenticationController",
                "AuthorizationController",
                "CustomOpenApiController",
                "DataController",
                "DataListsController",
                "DataTagsController",
                "DisableFormValueModelBinding",
                "DisableFormValueModelBindingAttribute",
                "ExternalApiController",
                "FileScanController",
                "HomeController",
                "InstancesController",
                "LookupOrganisationController",
                "LookupPersonController",
                "NotificationCallbackController",
                "NotificationCallbackResponse",
                "OptionsController",
                "PagesController",
                "PartiesController",
                "PaymentController",
                "PdfController",
                "ProcessController",
                "ProfileController",
                "RedirectController",
                "ResourceController",
                "SchemaPostVisitor",
                "SigningController",
                "Snippets",
                "StatelessDataController",
                "StatelessPagesController",
                "TextsController",
                "UserDefinedMetadataController",
                "ValidateController",
            ]
        ),
        ("Altinn.App.Api.Controllers.Conventions", ["ConfigureMvcJsonOptions"]),
        ("Altinn.App.Api.Helpers.Patch", ["DataPatchResult", "InternalPatchService"]),
        (
            "Altinn.App.Api.Helpers.RequestHandling",
            ["DataRestrictionValidation", "MultipartRequestReader", "RequestPart", "RequestPartValidator"]
        ),
        ("Altinn.App.Api.Infrastructure.Filters", ["ValidateAntiforgeryTokenIfAuthCookieAuthorizationFilter"]),
        ("Altinn.App.Api.Infrastructure.Middleware", ["SecurityHeadersMiddleware"]),
        ("Altinn.App.Api.Mappers", ["SimpleInstanceMapper"]),
        (
            "Altinn.App.Api.Models",
            [
                "AuthorizedOrganizationDetails",
                "DataDeleteResponse",
                "DataElementFileScanResult",
                "DataModelPairResponse",
                "DataPatchError",
                "DataPatchRequest",
                "DataPatchRequestMultiple",
                "DataPatchResponse",
                "DataPatchResponseMultiple",
                "DataPostErrorResponse",
                "DataPostResponse",
                "InstanceFileScanResult",
                "InstanceOwnerResponse",
                "InstanceResponse",
                "LookupOrganisationResponse",
                "LookupPersonRequest",
                "LookupPersonResponse",
                "NotificationStatus",
                "OrganisationDetails",
                "PartyResponse",
                "PersonDetails",
                "SetTagsRequest",
                "SetTagsResponse",
                "SigneeState",
                "SigningAuthorizedOrganizationsResponse",
                "SigningDataElementsResponse",
                "SigningStateResponse",
                "SimpleInstance",
                "TagsList",
                "UserActionRequest",
                "UserActionResponse",
                "UserDefinedMetadataDto",
            ]
        ),
    ];

    /// <summary>The namespace of each type, by its name.</summary>
    public static readonly IReadOnlyDictionary<string, string> Namespaces = _types
        .SelectMany(group => group.Names.Select(name => (Name: name, group.Namespace)))
        // MisspelledApis renames these before the code as it was left is read.
        .SelectMany(type =>
            type.Name.Contains("Organisation", StringComparison.Ordinal)
                ? [type, type with { Name = RenamedInV9(type.Name) }]
                : new[] { type }
        )
        .ToDictionary(type => type.Name, type => type.Namespace, StringComparer.Ordinal);

    /// <summary>The name <see cref="MisspelledApis"/> gives the type, which is its own when v9 spells it the same.</summary>
    public static string RenamedInV9(string name) =>
        name.Replace("Organisation", "Organization", StringComparison.Ordinal);
}
