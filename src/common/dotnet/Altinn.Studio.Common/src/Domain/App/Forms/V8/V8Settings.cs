namespace Altinn.Studio.Common.Domain.App;

/// <summary>Settings that v8 of the app library reads.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class V8Settings
{
    /// <summary>Whether the app removes hidden data when a task ends.</summary>
    public static AppSetting<bool> RemoveHiddenData { get; } = AppSetting.Flag("AppSettings:RemoveHiddenData");

    /// <summary>Whether the app validates required fields.</summary>
    public static AppSetting<bool> RequiredValidation { get; } = AppSetting.Flag("AppSettings:RequiredValidation");

    /// <summary>
    /// Whether the data API answers with validation issues as JSON where it used to answer with a text. v9 always
    /// does.
    /// </summary>
    public static AppSetting<bool> JsonObjectInDataResponse { get; } =
        AppSetting.Flag("FeatureManagement:JsonObjectInDataResponse");

    /// <summary>
    /// Whether the app APIs refuse to change data of a data type outside the tasks it is bound to. v9 always
    /// refuses.
    /// </summary>
    public static AppSetting<bool> EnforceDataTypeTaskId { get; } =
        AppSetting.Flag("AppSettings:EnforceDataTypeTaskId");

    /// <summary>
    /// Whether the legacy eFormidling shipment configured in application metadata is sent. Off when not given.
    /// v9 configures eFormidling as a service task in the process instead.
    /// </summary>
    public static AppSetting<bool> EnableEFormidling { get; } = AppSetting.Flag("AppSettings:EnableEFormidling");

    /// <summary>
    /// Whether the app exports its telemetry with OpenTelemetry, where it otherwise sends it with the Application
    /// Insights SDK. Off when not given. v9 always exports with OpenTelemetry.
    /// </summary>
    public static AppSetting<bool> UseOpenTelemetry { get; } = AppSetting.Flag("AppSettings:UseOpenTelemetry");

    /// <summary>
    /// Whether an app that exports with OpenTelemetry sends its telemetry to a collector, where it otherwise sends it
    /// to Application Insights. v9 always sends it to the collector the runtime or studioctl gives it.
    /// </summary>
    public static AppSetting<bool> UseOpenTelemetryCollector { get; } =
        AppSetting.Flag("AppSettings:UseOpenTelemetryCollector");

    /// <summary>The section of the settings of the Application Insights SDK, which v9 does not use.</summary>
    public const string ApplicationInsightsSection = "ApplicationInsights";

    /// <summary>
    /// The instrumentation key v8 sends telemetry to Application Insights with, read from the settings in development.
    /// </summary>
    public static AppSetting<string> ApplicationInsightsInstrumentationKey { get; } =
        AppSetting.Text(ApplicationInsightsSection + ":InstrumentationKey");

    /// <summary>
    /// The connection string v8 sends telemetry to Application Insights with, read from the settings in development.
    /// </summary>
    public static AppSetting<string> ApplicationInsightsConnectionString { get; } =
        AppSetting.Text(ApplicationInsightsSection + ":ConnectionString");

    /// <summary>The section of the settings of the Application Insights logger provider, which v9 does not have.</summary>
    public const string ApplicationInsightsLogging = "Logging:ApplicationInsights";

    /// <summary>The lowest level of the logs the Application Insights logger provider sends.</summary>
    public static AppSetting<string> ApplicationInsightsLogLevel { get; } =
        AppSetting.Text(ApplicationInsightsLogging + ":LogLevel:Default");

    /// <summary>
    /// The app's APIM subscription key, which v8 sends with each call to the platform. v9 sends none, since the
    /// platform proxy adds the app's own.
    /// </summary>
    public static AppSetting<string> SubscriptionKey { get; } = AppSetting.Text("PlatformSettings:SubscriptionKey");

    /// <summary>
    /// The section of the settings v8 signs the app's platform access token with. v9 signs none, since the platform
    /// proxy adds the token.
    /// </summary>
    public const string AccessTokenSettingsSection = "AccessTokenSettings";

    /// <summary>
    /// The address of the old PDF service. The libraries stopped reading it when that service went, in v8, but the
    /// template kept it.
    /// </summary>
    public static AppSetting<string> ApiPdfEndpoint { get; } = AppSetting.Text("PlatformSettings:ApiPdfEndpoint");

    /// <summary>
    /// What the keys of the OpenTelemetry SDK's own settings start with, ignoring case. The SDK reads them from the root
    /// of the configuration, where they are usually environment variables.
    /// </summary>
    public const string OpenTelemetrySdkPrefix = "OTEL_";

    /// <summary>
    /// The section v8 binds the settings of Fiks Arkiv from when the app's code names none. An app names another with
    /// <c>WithFiksArkivConfig</c> or <c>ConfigureFiksArkiv</c>.
    /// </summary>
    public const string FiksArkivSection = "FiksArkivSettings";

    /// <summary>
    /// The section v8 binds the built-in Maskinporten client's settings from when the app's code names none. An app
    /// names another with <c>ConfigureMaskinportenClient</c> or <c>WithMaskinportenConfig</c>. v9 reads credentials
    /// from the platform-provisioned file instead.
    /// </summary>
    public const string MaskinportenSection = "MaskinportenSettings";

    /// <summary>
    /// Whether the Fiks Arkiv task confirms the instance as complete once the archive has confirmed the record. Off
    /// when not given. v9 confirms an instance only when its process ends, if application metadata says so.
    /// </summary>
    public static SectionSetting<bool> FiksArkivMarkInstanceComplete { get; } =
        SectionSetting.Flag("SuccessHandling:MarkInstanceComplete");

    /// <summary>
    /// Whether the Fiks Arkiv task moves the process on once the archive has confirmed the record. On when not given.
    /// v9 always does.
    /// </summary>
    public static SectionSetting<bool> FiksArkivMoveOnSuccess { get; } =
        SectionSetting.Flag("SuccessHandling:MoveToNextTask");

    /// <summary>
    /// Whether the Fiks Arkiv task moves the process on, with the error action, when sending to the archive fails,
    /// where it otherwise fails the task. On when not given. v9 always does when the archiving cannot succeed.
    /// </summary>
    public static SectionSetting<bool> FiksArkivMoveOnError { get; } =
        SectionSetting.Flag("ErrorHandling:MoveToNextTask");

    /// <summary>
    /// The action the Fiks Arkiv task moves the process on with when the archiving fails. <c>reject</c> when not given,
    /// in v9 too.
    /// </summary>
    public static SectionSetting<string> FiksArkivErrorAction { get; } = SectionSetting.Text("ErrorHandling:Action");

    /// <summary>
    /// The settings that v9 takes from the runtime, or from studioctl for a local run, with what v8 gave an app for each.
    /// The runtime gives them as runtime configuration, or as an environment variable for the address the app listens
    /// on. Both override the app's files, so v9 never reads one of these from them.
    /// </summary>
    public static ValueList<V8RuntimeSetting> RuntimeSettings { get; } =
    [
        new("GeneralSettings:HostName", "local.altinn.cloud"),
        new("GeneralSettings:ExternalAppBaseUrl", "http://{hostName}/{org}/{app}/"),
        new("PlatformSettings:ApiStorageEndpoint", "http://localhost:5101/storage/api/v1/"),
        new("PlatformSettings:ApiRegisterEndpoint", "http://localhost:5101/register/api/v1/"),
        new("PlatformSettings:ApiProfileEndpoint", "http://localhost:5101/profile/api/v1/"),
        new("PlatformSettings:ApiAuthenticationEndpoint", "http://localhost:5101/authentication/api/v1/"),
        new("PlatformSettings:ApiAuthorizationEndpoint", "http://localhost:5101/authorization/api/v1/"),
        new("PlatformSettings:ApiAccessManagementEndpoint", "http://localhost:5101/accessmanagement/api/v1/"),
        new("PlatformSettings:ApiCorrespondenceEndpoint", "http://localhost:5101/correspondence/api/v1/"),
        new("PlatformSettings:ApiNotificationEndpoint", "http://localhost:5101/notifications/api/v1/"),
        new("PlatformSettings:ApiEventsEndpoint", "http://localhost:5101/events/api/v1/"),
        new("PlatformSettings:ApiPdf2Endpoint", "http://localhost:5300/pdf"),
        new("PlatformSettings:ApiWorkflowEngineEndpoint", "http://localhost:9090/api/v1/"),
        new(
            "PlatformSettings:Altinn3LibraryApiEndpoint",
            "https://studioprodsc.blob.core.windows.net/studioprodsharedcontentcontainer/"
        ),
        new("EFormidlingClientSettings:BaseUrl", null),
        new("AppSettings:EFormidlingSender", "910075918"),
        new("AppSettings:OpenIdWellKnownEndpoint", "http://localhost:5101/authentication/api/v1/openid/"),
        new("AppSettings:RuntimeCookieName", "AltinnStudioRuntime"),
        new("GeneralSettings:AltinnPartyCookieName", "AltinnPartyId"),
        new("PlatformFrontendSettings:PostalCodesUrl", "https://altinncdn.no/postcodes/registry.json"),
        new("PlatformFrontendSettings:AltinnLogoUrl", "https://altinncdn.no/img/Altinn-logo-blue.svg"),
        new(
            "PlatformFrontendSettings:HelpCircleIllustrationUrl",
            "https://altinncdn.no/img/illustration-help-circle.svg"
        ),
        new("PlatformFrontendSettings:LoginUrl", null),
        new("PlatformFrontendSettings:LogoutUrl", null),
        new("PlatformFrontendSettings:UpgradeAuthenticationLevelUrl", null),
        new("PlatformFrontendSettings:AllFormsUrl", null),
        new("PlatformFrontendSettings:AccessManagementUrl", null),
        new("PlatformFrontendSettings:RolesAndRightsHelpUrl", null),
        new("PlatformFrontendSettings:AccessManagementChangeAndRedirectUrl", null),
        new("PlatformFrontendSettings:ArbeidsflateInboxUrl", null),
        new("PlatformFrontendSettings:ArbeidsflateDialogUrl", null),
        new("PlatformFrontendSettings:ArbeidsflateProfileUrl", null),
        new("PlatformFrontendSettings:ArbeidsflatePartiesUrl", null),
        new("PlatformFrontendSettings:BrokerApiBaseUrl", null),
        new("AppSettings:AppFrontendAssetBaseUrl", null),
        new("Kestrel:EndPoints:Http:Url", "http://*:5005"),
    ];

    /// <summary>The settings that told v8 where in the app its folders and files are.</summary>
    public static ValueList<V8AppFileLocation> AppFileLocations { get; } =
    [
        new("AppSettings:AppBasePath", ""),
        new("AppSettings:ConfigurationFolder", "config/"),
        new("AppSettings:OptionsFolder", "options/"),
        new("AppSettings:UiFolder", "ui/"),
        new("AppSettings:ModelsFolder", "models/"),
        new("AppSettings:TextFolder", "texts/"),
        new("AppSettings:ProcessFolder", "process/"),
        new("AppSettings:AuthorizationFolder", "authorization/"),
        new("AppSettings:FormLayoutSettingsFileName", "Settings.json"),
        new("AppSettings:FooterFileName", "footer.json"),
        new("AppSettings:JsonSchemaFileName", "schema.json"),
        new("AppSettings:ValidationConfigurationFileName", "validation.json"),
        new("AppSettings:CalculationConfigurationFileName", "calculation.json"),
        new("AppSettings:ApplicationMetadataFileName", "applicationmetadata.json"),
        new("AppSettings:ApplicationXACMLPolicyFileName", "policy.xml"),
        new("AppSettings:ProcessFileName", "process.bpmn"),
    ];
}
