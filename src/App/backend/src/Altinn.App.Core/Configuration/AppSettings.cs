namespace Altinn.App.Core.Configuration;

/// <summary>
/// Class that represents the ServiceRepositorySettings
/// </summary>
// TODO: IOptions validation so that we know which of these properties are required
public class AppSettings
{
    /// <summary>
    /// Gets or sets The name of the FormLayout json file Name
    /// </summary>
    public string FormLayoutJSONFileName { get; set; } = "FormLayout.json";

    /// <summary>
    /// Gets or sets React file name
    /// </summary>
    public string RuntimeAppFileName { get; set; } = "runtime.js";

    /// <summary>
    /// Gets or sets React CSS file name
    /// </summary>
    public string RuntimeCssFileName { get; set; } = "runtime.css";

    /// <summary>
    /// Gets or sets styles config file name for the app.
    /// </summary>
    public string ServiceStylesConfigFileName { get; set; } = "Styles.json";

    /// <summary>
    /// Gets or sets the frontend asset URL used by the generated controller index page.
    /// </summary>
    /// <remarks>
    /// This setting is only honored when the host runs in the Development environment. PDF rendering runs in a
    /// container, so avoid loopback URLs such as <c>localhost</c> because they resolve inside the container.
    /// </remarks>
    public string? AppFrontendAssetBaseUrl { get; set; }

    /// <summary>
    /// Open Id Connect Well known endpoint
    /// </summary>
#nullable disable
    public string OpenIdWellKnownEndpoint { get; set; }

    /// <summary>
    /// App OIDC provider for application that overrides the default OIDC provider in platform
    /// </summary>
    public string AppOidcProvider { get; set; }

    /// <summary>
    /// Name of the cookie for runtime
    /// </summary>
    public string RuntimeCookieName { get; set; }

#nullable restore

    /// <summary>
    /// Option to disable csrf check
    /// </summary>
    public bool DisableCsrfCheck { get; set; }

    /// <summary>
    /// Cache lifetime for app resources
    /// </summary>
    public int CacheResourceLifeTimeInSeconds { get; set; } = 3600;

    /// <summary>
    /// Gets or sets a value indicating whether the app should send events to the Events component.
    /// </summary>
    public bool RegisterEventsWithEventsComponent { get; set; }

    /// <summary>
    /// Gets or sets the sender of the eFormidling shipment.
    /// </summary>
    /// <remarks>
    /// If overriding for testing purposes, ensure to only update appsettings.Development.
    /// Integration will not work if value is overridden in staging or production.
    /// </remarks>
    public string EFormidlingSender { get; set; } = "910075918";

    /// <summary>
    /// Gets or sets the version of the application.
    /// </summary>
#nullable disable
    public string AppVersion { get; set; }

#nullable restore

    /// <summary>
    /// Enable the functionality to load layout in backend and remove data from hidden components before task completion.
    /// Enabled by default.
    /// </summary>
    public bool RemoveHiddenData { get; set; } = true;

    /// <summary>
    /// Run the built-in data annotation and XSD validation on a copy of the data where data from hidden components
    /// is removed, without removing the hidden data from the stored data model.
    /// </summary>
    /// <remarks>
    /// This is always done when <see cref="RemoveHiddenData"/> is enabled. Enable this setting when it is disabled,
    /// to avoid errors on hidden fields that the user can't see or fix. Custom validators choose for themselves
    /// with <see cref="Features.IValidator.ShouldRunAfterRemovingHiddenData"/>.
    /// </remarks>
    public bool ValidateWithoutHiddenData { get; set; }

    /// <summary>
    /// Enable the functionality to load layout in backend and validate required fields as defined in the layout.
    /// Enabled by default. When a component is marked as required using expressions, that is evaluated on the backend.
    /// </summary>
    public bool RequiredValidation { get; set; } = true;

    /// <summary>
    /// Enable the functionality to run expression validation in backend.
    /// Enabled by default.
    /// </summary>
    public bool ExpressionValidation { get; set; } = true;

    /// <summary>
    /// Enable the functionality to validate form data against corresponding XSD if present
    /// </summary>
    public bool XsdValidation { get; set; }

    /// <summary>
    /// Whether the state the app hands the workflow engine carries the instance's data models. When off, each
    /// workflow callback reads them from Storage instead, at the blob versions the instance metadata in the state
    /// lists. Off keeps the data models out of the engine's database at the cost of Storage reads per callback.
    /// When not set, it is on only in development, where the workflow engine's dashboard can show what each step did to
    /// the data models. Staging environments such as TT02 and production leave them out, as does any environment name
    /// the app does not recognize.
    /// </summary>
    public bool? CacheFormDataInWorkflowState { get; set; }

    /// <summary>
    /// Whether the app encrypts the callback state, command payloads and forwarded mailbox messages it hands the
    /// workflow engine, so the engine's database does not hold them in readable form. The request context, including
    /// the acting user, stays readable. The key is derived from the app's <c>WorkflowEngineCallback</c> codes: the
    /// newest one issued at least an hour ago, so every pod has loaded it. Only writing follows this setting: the app
    /// reads both encrypted and plain values, so changing it does not break running workflows. When not set, it is off
    /// in development, such as localtest, and on in every other environment, TT02 included, and in one whose name the
    /// app does not recognize.
    /// </summary>
    public bool? EncryptWorkflowEngineData { get; set; }

    /// <summary>
    /// Enables OpenTelemetry as a substitute for Application Insights SDK
    /// Improves instrumentation throughout the Altinn app libraries.
    /// </summary>
    public bool UseOpenTelemetry { get; set; }

    /// <summary>
    /// Use OpenTelemetry collector via OTLP exporter instead of Azure Monitor exporters.
    /// </summary>
    public bool UseOpenTelemetryCollector { get; set; }
}
