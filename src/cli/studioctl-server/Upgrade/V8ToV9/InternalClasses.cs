namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>A service class of the app library that v9 makes internal.</summary>
/// <param name="Namespace">The namespace of the class.</param>
/// <param name="Interface">The full name of the interface an app reaches the service by in v9, if there is one.</param>
/// <param name="Registered">
/// The lifetime the libraries register the class with for the interface, when they register it for the interface in
/// v9 under the name the interface had in v8, so that the interface resolves to the class.
/// </param>
/// <param name="Note">What the app gets through the interface that it did not get from the class.</param>
internal sealed record InternalClass(
    string Namespace,
    string? Interface,
    ServiceLifetime? Registered = null,
    string? Note = null
)
{
    public string? InterfaceName => Interface?[(Interface.LastIndexOf('.') + 1)..];
}

internal static class InternalClasses
{
    /// <summary>The namespace of the HTTP clients, each of which the libraries register with <c>AddHttpClient</c>.</summary>
    public const string Clients = "Altinn.App.Core.Infrastructure.Clients";

    /// <summary>The classes by their name.</summary>
    public static readonly IReadOnlyDictionary<string, InternalClass> ByName = new Dictionary<string, InternalClass>(
        StringComparer.Ordinal
    )
    {
        ["AppResourcesSI"] = new(
            "Altinn.App.Core.Implementation",
            "Altinn.App.Core.Internal.App.IAppResources",
            ServiceLifetime.Singleton
        ),
        ["AltinnPartyClient"] = new(
            Clients + ".Register",
            "Altinn.App.Core.Internal.Registers.IAltinnPartyClient",
            ServiceLifetime.Transient
        ),
        ["AppMetadata"] = new(
            "Altinn.App.Core.Internal.App",
            "Altinn.App.Core.Internal.App.IAppMetadata",
            ServiceLifetime.Singleton
        ),
        ["AppOptionsFactory"] = new("Altinn.App.Core.Features.Options", null),
        ["AppOptionsFileHandler"] = new(
            "Altinn.App.Core.Features.Options",
            "Altinn.App.Core.Features.Options.IAppOptionsFileHandler",
            ServiceLifetime.Transient
        ),
        ["AppOptionsService"] = new(
            "Altinn.App.Core.Features.Options",
            "Altinn.App.Core.Features.Options.IAppOptionsService",
            ServiceLifetime.Transient
        ),
        ["ApplicationClient"] = new(
            Clients + ".Storage",
            "Altinn.App.Core.Internal.App.IApplicationClient",
            ServiceLifetime.Transient
        ),
        ["AuthenticationClient"] = new(
            Clients + ".Authentication",
            "Altinn.App.Core.Internal.Auth.IAuthenticationClient",
            ServiceLifetime.Transient
        ),
        ["AuthorizationClient"] = new(
            Clients + ".Authorization",
            "Altinn.App.Core.Internal.Auth.IAuthorizationClient",
            ServiceLifetime.Transient
        ),
        ["AuthorizationService"] = new(
            "Altinn.App.Core.Internal.Auth",
            "Altinn.App.Core.Internal.Auth.IAuthorizationService",
            ServiceLifetime.Transient
        ),
        ["ConfirmationProcessTask"] = new(
            "Altinn.App.Core.Internal.Process.ProcessTasks",
            "Altinn.App.Core.Internal.Process.ProcessTasks.IProcessTask"
        ),
        ["CustomTelemetryInitializer"] = new(
            "Altinn.App.Api.Infrastructure.Telemetry",
            "Microsoft.ApplicationInsights.Extensibility.ITelemetryInitializer"
        ),
        ["DataAnnotationValidator"] = new(
            "Altinn.App.Core.Features.Validation.Default",
            "Altinn.App.Core.Features.IFormDataValidator"
        ),
        ["DataClient"] = new(
            Clients + ".Storage",
            "Altinn.App.Core.Internal.Data.IDataClient",
            ServiceLifetime.Transient
        ),
        ["DataListsFactory"] = new("Altinn.App.Core.Features.DataLists", null),
        ["DataListsService"] = new(
            "Altinn.App.Core.Features.DataLists",
            "Altinn.App.Core.Features.DataLists.IDataListsService",
            ServiceLifetime.Transient
        ),
        ["DataProcessTask"] = new(
            "Altinn.App.Core.Internal.Process.ProcessTasks",
            "Altinn.App.Core.Internal.Process.ProcessTasks.IProcessTask"
        ),
        ["DefaultAppModel"] = new(
            "Altinn.App.Core.Internal.AppModel",
            "Altinn.App.Core.Internal.AppModel.IAppModel",
            ServiceLifetime.Transient
        ),
        ["DefaultDataElementValidator"] = new(
            "Altinn.App.Core.Features.Validation.Default",
            "Altinn.App.Core.Features.IDataElementValidator"
        ),
        ["DefaultEFormidlingReceivers"] = new(
            "Altinn.App.Core.EFormidling.Implementation",
            "Altinn.App.Core.EFormidling.Interface.IEFormidlingReceivers"
        ),
        ["DefaultTaskValidator"] = new(
            "Altinn.App.Core.Features.Validation.Default",
            "Altinn.App.Core.Features.ITaskValidator"
        ),
        ["EventsClient"] = new(
            Clients + ".Events",
            "Altinn.App.Core.Internal.Events.IEventsClient",
            ServiceLifetime.Transient
        ),
        ["ExclusiveGatewayFactory"] = new("Altinn.App.Core.Internal.Process", null),
        ["ExpressionValidator"] = new(
            "Altinn.App.Core.Features.Validation.Default",
            "Altinn.App.Core.Features.IValidator"
        ),
        ["ExpressionsExclusiveGateway"] = new(
            "Altinn.App.Core.Internal.Process",
            "Altinn.App.Core.Features.IProcessExclusiveGateway"
        ),
        ["ExternalApiService"] = new(
            "Altinn.App.Core.Features.ExternalApi",
            "Altinn.App.Core.Features.ExternalApi.IExternalApiService",
            ServiceLifetime.Transient
        ),
        ["FeedbackProcessTask"] = new(
            "Altinn.App.Core.Internal.Process.ProcessTasks",
            "Altinn.App.Core.Internal.Process.ProcessTasks.IProcessTask"
        ),
        ["FileAnalysisService"] = new(
            "Altinn.App.Core.Features.FileAnalysis",
            "Altinn.App.Core.Features.FileAnalysis.IFileAnalysisService"
        ),
        ["FileAnalyzerFactory"] = new(
            "Altinn.App.Core.Features.FileAnalysis",
            "Altinn.App.Core.Features.FileAnalysis.IFileAnalyzerFactory"
        ),
        ["FileValidationService"] = new(
            "Altinn.App.Core.Internal.Validation",
            "Altinn.App.Core.Internal.Validation.IFileValidationService",
            ServiceLifetime.Transient
        ),
        ["FileValidatorFactory"] = new(
            "Altinn.App.Core.Internal.Validation",
            "Altinn.App.Core.Internal.Validation.IFileValidatorFactory",
            ServiceLifetime.Transient
        ),
        ["FormBootstrapService"] = new("Altinn.App.Core.Features.Bootstrap", null),
        ["InstanceAppOptionsFactory"] = new("Altinn.App.Core.Features.Options", null),
        ["InstanceDataListsFactory"] = new("Altinn.App.Core.Features.DataLists", null),
        ["InstanceClient"] = new(
            Clients + ".Storage",
            "Altinn.App.Core.Internal.Instances.IInstanceClient",
            ServiceLifetime.Transient
        ),
        ["InstanceEventClient"] = new(
            Clients + ".Storage",
            "Altinn.App.Core.Internal.Instances.IInstanceEventClient",
            ServiceLifetime.Transient
        ),
        ["JoinedAppOptionsProvider"] = new(
            "Altinn.App.Core.Features.Options",
            "Altinn.App.Core.Features.IAppOptionsProvider"
        ),
        ["LayoutEvaluatorStateInitializer"] = new(
            "Altinn.App.Core.Internal.Expressions",
            "Altinn.App.Core.Internal.Expressions.ILayoutEvaluatorStateInitializer",
            ServiceLifetime.Transient
        ),
        ["NullInstantiationProcessor"] = new(
            "Altinn.App.Core.Features.DataProcessing",
            "Altinn.App.Core.Features.IInstantiationProcessor"
        ),
        ["NullInstantiationValidator"] = new(
            "Altinn.App.Core.Features.Validation",
            "Altinn.App.Core.Features.IInstantiationValidator"
        ),
        ["NullTypeProcessTask"] = new(
            "Altinn.App.Core.Internal.Process.ProcessTasks",
            "Altinn.App.Core.Internal.Process.ProcessTasks.IProcessTask"
        ),
        ["PdfService"] = new(
            "Altinn.App.Core.Internal.Pdf",
            "Altinn.App.Core.Internal.Pdf.IPdfService",
            ServiceLifetime.Transient
        ),
        ["PersonClient"] = new(
            Clients + ".Register",
            "Altinn.App.Core.Internal.Registers.IPersonClient",
            ServiceLifetime.Transient
        ),
        ["PrefillSI"] = new(
            "Altinn.App.Core.Implementation",
            "Altinn.App.Core.Internal.Prefill.IPrefill",
            ServiceLifetime.Transient
        ),
        ["ProcessClient"] = new(
            Clients + ".Storage",
            "Altinn.App.Core.Internal.Process.IProcessClient",
            ServiceLifetime.Transient
        ),
        ["ProcessNavigator"] = new(
            "Altinn.App.Core.Internal.Process",
            "Altinn.App.Core.Internal.Process.IProcessNavigator",
            ServiceLifetime.Transient
        ),
        ["ProcessReader"] = new(
            "Altinn.App.Core.Internal.Process",
            "Altinn.App.Core.Internal.Process.IProcessReader",
            ServiceLifetime.Singleton
        ),
        ["ProfileClientCachingDecorator"] = new(
            Clients + ".Profile",
            "Altinn.App.Core.Internal.Profile.IProfileClient"
        ),
        ["ProfileClient"] = new(
            Clients + ".Profile",
            "Altinn.App.Core.Internal.Profile.IProfileClient",
            Note: "which serves user profiles from a cache where the class read a fresh one each time"
        ),
        ["RegisterERClient"] = new(
            Clients + ".Register",
            "Altinn.App.Core.Internal.Registers.IOrganizationClient",
            ServiceLifetime.Transient
        ),
        ["RequiredLayoutValidator"] = new(
            "Altinn.App.Core.Features.Validation.Default",
            "Altinn.App.Core.Features.IValidator"
        ),
        ["SecretsClient"] = new(Clients + ".KeyVault", "Altinn.App.Core.Internal.Secrets.ISecretsClient"),
        ["SecretsLocalClient"] = new(Clients + ".KeyVault", "Altinn.App.Core.Internal.Secrets.ISecretsClient"),
        ["SendOnProcessNotEnded"] = new(
            "Altinn.App.Core.Features.Notifications.Cancellation",
            "Altinn.App.Core.Features.Notifications.Cancellation.ICancelInstantiationNotification"
        ),
        ["SignClient"] = new(
            Clients + ".Storage",
            "Altinn.App.Core.Internal.Sign.ISignClient",
            ServiceLifetime.Transient
        ),
        ["UserActionAuthorizerProvider"] = new(
            "Altinn.App.Core.Internal.Process.Authorization",
            "Altinn.App.Core.Internal.Process.Authorization.IUserActionAuthorizerProvider"
        ),
        ["UserTokenProvider"] = new(
            "Altinn.App.Core.Implementation",
            "Altinn.App.Core.Internal.Auth.IUserTokenProvider",
            ServiceLifetime.Transient
        ),
        ["ValidationService"] = new(
            "Altinn.App.Core.Internal.Validation",
            "Altinn.App.Core.Internal.Validation.IValidationService",
            ServiceLifetime.Transient
        ),
        ["ValidatorFactory"] = new(
            "Altinn.App.Core.Internal.Validation",
            "Altinn.App.Core.Internal.Validation.IValidatorFactory",
            ServiceLifetime.Transient
        ),
    };
}
