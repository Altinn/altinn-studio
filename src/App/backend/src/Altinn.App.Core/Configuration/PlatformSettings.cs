namespace Altinn.App.Core.Configuration;

/// <summary>
/// Represents a set of configuration options when communicating with the platform API.
/// Instances of this class is initialized with values from app settings. Some values can be overridden by environment variables.
/// </summary>
public class PlatformSettings
{
    /// <summary>
    /// Gets or sets the url for the Storage API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiStorageEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Register API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiRegisterEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Profile API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiProfileEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Authentication API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiAuthenticationEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Authorization API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiAuthorizationEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Events API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiEventsEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the new browser based PDF API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiPdf2Endpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Notification API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiNotificationEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Correspondence API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiCorrespondenceEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Access Management (Delegation) API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiAccessManagementEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the url for the Workflow Engine API endpoint.
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string ApiWorkflowEngineEndpoint { get; set; } = null!;

    /// <summary>
    /// Gets or sets the subscription key value to use in requests against the platform.
    /// A new subscription key is generated automatically every time an app is deployed to an environment. The new key is then automatically
    /// added to the environment for the app code during deploy. This will override the value stored in app settings.
    /// </summary>
#nullable disable
    public string SubscriptionKey { get; set; }

#nullable restore

    /// <summary>
    /// Url to Altinn3 library api endpoint that serves shared and updated resources like codelists...
    /// </summary>
    // ! Runtime configuration supplies it, and the libraries refuse to start without it.
    public string Altinn3LibraryApiEndpoint { get; set; } = null!;
}
