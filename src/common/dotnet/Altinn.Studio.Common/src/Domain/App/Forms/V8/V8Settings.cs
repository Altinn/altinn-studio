namespace Altinn.Studio.Common.Domain.App;

/// <summary>Settings that v8 of the app library reads and v9 does not.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
static class V8Settings
{
    /// <summary>The host name the app is reached at. In v9 the platform and studioctl set it.</summary>
    public static AppSetting<string> HostName { get; } = AppSetting.Text("GeneralSettings:HostName");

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
