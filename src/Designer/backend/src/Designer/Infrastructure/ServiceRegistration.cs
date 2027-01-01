#nullable disable
using System.Net.Http;
using Altinn.Common.AccessTokenClient.Services;
using Altinn.Studio.AppDist;
using Altinn.Studio.Common;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Altinn.Studio.DataModeling.Converter.Interfaces;
using Altinn.Studio.DataModeling.Converter.Json;
using Altinn.Studio.DataModeling.Converter.Xml;
using Altinn.Studio.DataModeling.Json;
using Altinn.Studio.DataModeling.Validator.Json;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Configuration.Extensions;
using Altinn.Studio.Designer.Evaluators;
using Altinn.Studio.Designer.Factories;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Repository;
using Altinn.Studio.Designer.Repository.Implementation;
using Altinn.Studio.Designer.Repository.ORMImplementation;
using Altinn.Studio.Designer.Repository.ORMImplementation.Data;
using Altinn.Studio.Designer.Services.Implementation;
using Altinn.Studio.Designer.Services.Implementation.Assistant;
using Altinn.Studio.Designer.Services.Implementation.Checkouts;
using Altinn.Studio.Designer.Services.Implementation.GitOps;
using Altinn.Studio.Designer.Services.Implementation.Organisation;
using Altinn.Studio.Designer.Services.Implementation.ProcessModeling;
using Altinn.Studio.Designer.Services.Implementation.Validation;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Assistant;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.GitOps;
using Altinn.Studio.Designer.Services.Interfaces.Organisation;
using Altinn.Studio.Designer.Services.Interfaces.Validation;
using Altinn.Studio.Designer.Services.Locking;
using Altinn.Studio.Designer.Services.Runtime;
using Altinn.Studio.Designer.Telemetry;
using Altinn.Studio.Designer.TypedHttpClients.ImageClient;
using Medallion.Threading;
using Medallion.Threading.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static Altinn.Studio.DataModeling.Json.Keywords.JsonSchemaKeywords;

namespace Altinn.Studio.Designer.Infrastructure;

/// <summary>
/// Contains extension methods for registering services to the DI container
/// </summary>
public static class ServiceRegistration
{
    /// <summary>
    /// Extension method that registers services to the DI container
    /// </summary>
    /// <param name="services">The Microsoft.Extensions.DependencyInjection.IServiceCollection for adding services.</param>
    /// <param name="configuration">The configuration for the project</param>
    public static IServiceCollection RegisterServiceImplementations(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.AddTransient<IRepository, RepositoryService>();
        services.AddTransient<IAppRepositorySearchService, AppRepositorySearchService>();
        services.AddTransient<ISchemaModelService, SchemaModelService>();
        services.AddTransient<IPrefillService, PrefillService>();
        services.AddTransient<AltinnGitRepositoryFactory>();
        services.AddTransient<IAltinnGitRepositoryFactory, AltinnGitRepositoryFactory>();
        services.AddTransient<IBlobContainerClientFactory, AzureBlobContainerClientFactory>();
        services.AddTransient<IRepositoryCleanupService, RepositoryCleanupService>();
        services.AddTransient<RepositoryCleanupCandidateSource>();
        services.AddTransient<RepositoryCleanupCandidateProcessor>();
        services.AddTransient<RepositoryFileTimestampScanner>();
        services.AddTransient<IRepositoryDirectoryCleaner, RepositoryDirectoryCleaner>();
        services.AddTransient<IRepositoryRepackService, RepositoryRepackService>();
        services.AddSingleton<GitCommandLine>();

        services.AddSingleton<IDistributedLockProvider>(_ =>
        {
            PostgreSQLSettings postgresSettings = configuration
                .GetSection(nameof(PostgreSQLSettings))
                .Get<PostgreSQLSettings>();
            return new PostgresDistributedSynchronizationProvider(postgresSettings.FormattedConnectionString());
        });
        services.AddSingleton<ILockService, LockService>();
        services.AddTransient<GitRemote>();
        services.AddTransient<CheckoutGit>();
        services.AddTransient<IRepoCheckout, RepoCheckout>();
        services.AddTransient<IFolderHistoryReader, FolderHistoryReader>();
        services.AddTransient<IOrgLibraryPublisher, OrgLibraryPublisher>();
        services.AddTransient<IGitOpsClone, GitOpsClone>();

        services.AddSingleton(configuration);

        services.AddHttpClient(nameof(OciRegistrySource));
        services.AddSingleton<IAppDistProvider>(serviceProvider =>
        {
            AppDistSettings appDistSettings = serviceProvider.GetRequiredService<IOptions<AppDistSettings>>().Value;
            ServiceRepositorySettings repositorySettings = serviceProvider
                .GetRequiredService<IOptions<ServiceRepositorySettings>>()
                .Value;
            HttpClient httpClient = serviceProvider
                .GetRequiredService<IHttpClientFactory>()
                .CreateClient(nameof(OciRegistrySource));
            return new AppDistProvider(
                new OciRegistrySource(httpClient, appDistSettings.Repository),
                new FileSystemAppDistStore(appDistSettings.ResolveCacheDirectory(repositorySettings.RepositoryLocation))
            );
        });

        services.AddDbContext<DesignerdbContext>(options =>
        {
            PostgreSQLSettings postgresSettings = configuration
                .GetSection(nameof(PostgreSQLSettings))
                .Get<PostgreSQLSettings>();
            options.UseNpgsql(postgresSettings.FormattedConnectionString());
        });

        services.AddScoped<IReleaseRepository, ReleaseRepository>();
        services.AddScoped<IDeploymentRepository, DeploymentRepository>();
        services.AddScoped<IDeployEventRepository, DeployEventRepository>();
        services.AddScoped<IAppScopesRepository, AppScopesRepository>();
        services.AddScoped<IAppSettingsRepository, AppSettingsRepository>();
        services.AddScoped<IAppActivityRepository, AppActivityRepository>();
        services.AddScoped<IChatRepository, ChatRepository>();
        services.AddScoped<IResourceRegistryRepository, ResourceRegistryRepository>();
        services.AddScoped<IApiKeyRepository, ApiKeyRepository>();
        services.AddScoped<IContactPointsRepository, ContactPointRepository>();
        services.AddScoped<IAdminAuditLogRepository, AdminAuditLogRepository>();
        services.AddScoped<IAdminAuditLogger, AdminAuditLogger>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IImageUrlValidationService, ImageUrlValidationService>();
        services.AddScoped<IUrlPolicyValidator, UrlPolicyValidator>();
        services.AddScoped<IUserOrganizationService, UserOrganizationService>();
        services.AddScoped<ICanUseFeatureEvaluator, CanUseUploadDataModelEvaluator>();
        services.AddScoped<ICanUseFeatureEvaluator, CanUseAiAssistantEvaluator>();
        services.AddScoped<ICanUseAiAssistantEvaluator, CanUseAiAssistantEvaluator>();
        services.AddTransient<IReleaseService, ReleaseService>();
        // Designer embeds the contract files it was built with, through src/common/app-contract/app-contract.props.
        services.AddSingleton(_ => AppContractResources.Read(typeof(ReleaseAcceptor).Assembly));
        services.AddTransient<IReleaseAcceptor, ReleaseAcceptor>();
        services.AddTransient<IDeploymentService, DeploymentService>();
        services.AddTransient<AppRuntime>();
        services.AddTransient<IAppScopesService, AppScopesService>();
        services.AddTransient<IAppSettingsService, AppSettingsService>();
        services.AddTransient<IContactPointsService, ContactPointsService>();
        services.AddTransient<IChatService, ChatService>();
        services.AddTransient<IAppInactivityUndeployService, AppInactivityUndeployService>();
        services.AddTransient<IAppResourcesService, AppResourcesService>();
        services.AddTransient<INotificationService, NotificationService>();
        services.AddSingleton<NotificationMetrics>();
        services.AddSingleton<AppDeployMetrics>();
        services.AddTransient<IAlertsService, AlertsService>();
        services.AddTransient<IMetricsService, MetricsService>();
        services.AddTransient<IReportService, ReportService>();
        services.AddTransient<IApplicationInformationService, ApplicationInformationService>();
        services.AddTransient<IApplicationMetadataService, ApplicationMetadataService>();
        services.AddTransient<IAuthorizationPolicyService, AuthorizationPolicyService>();
        services.AddTransient<ITextResourceService, TextResourceService>();
        services.AddTransient<IAccessTokenGenerator, AccessTokenGenerator>();
        services.AddTransient<ISigningCredentialsResolver, SigningCredentialsResolver>();
        services.AddTransient<ITextsService, TextsService>();
        services.AddTransient<IOptionsService, OptionsService>();
        services.AddTransient<IOptionListReferenceService, OptionListReferenceService>();
        services.AddTransient<IOrgCodeListService, OrgCodeListService>();
        services.AddTransient<IOrgContentService, OrgContentService>();
        services.AddTransient<IEnvironmentsService, EnvironmentsService>();
        services.AddTransient<IResourceEnvironmentsService, ResourceEnvironmentsService>();
        services.AddSingleton<IStudioctlInstallScriptService, StudioctlInstallScriptService>();
        services.AddScoped<StudioctlAuthService>();
        services.AddHttpClient<IOrgService, OrgService>();
        services.AddHttpClient<ImageClient>();
        services.AddTransient<IAppVersionService, AppVersionService>();
        services.AddTransient<IAppDevelopmentService, AppDevelopmentService>();
        services.AddTransient<IUiFoldersService, UiFoldersService>();
        services.AddTransient<ILayoutReferenceUpdater, LayoutReferenceUpdater>();
        services.AddTransient<ITaskNavigationService, TaskNavigationService>();
        services.AddTransient<IProcessModelingService, ProcessModelingService>();
        services.AddTransient<IImagesService, ImagesService>();
        services.AddTransient<ILayoutService, LayoutService>();
        services.AddTransient<IOrgTextsService, OrgTextsService>();
        services.AddTransient<CanUseFeatureEvaluatorRegistry>();
        services.AddSingleton<IAssistantWebSocketService, AssistantWebSocketService>();
        services.AddHttpClient<IAssistantServiceClient, AssistantServiceClient>();
        services.AddTransient<IAssistantWorkflowService, AssistantWorkflowService>();
        services.AddTransient<IAssistantWorkingCopy, AssistantWorkingCopy>();
        services.RegisterDatamodeling(configuration);
        services.AddTransient<IGiteaContentLibraryService, GiteaContentLibraryService>();
        services.AddTransient<IGitOpsConfigurationManager, GitRepoGitOpsConfigurationManager>();
        services.AddTransient<IGitOpsManifestsRenderer, GitOpsManifestsRenderer>();
        services.AddTransient<IOrgLibraryService, OrgLibraryService>();
        services.AddTransient<IAltinnAppServiceResourceService, AltinnAppServiceResourceService>();
        services.AddTransient<ITaskDefaultDataTypeBindingValidator, TaskDefaultDataTypeBindingValidator>();
        services.AddTransient<ICustomTemplateService, CustomTemplateService>();
        services.AddSingleton<IAppTemplateCatalog, AppTemplateCatalog>();
        services.AddTransient<IStudioOidcUsernameProvider, GiteaDbStudioOidcUsernameProvider>();
        services.AddScoped<IApiKeyService, ApiKeyService>();
        services.AddScoped<IBotAccountService, BotAccountService>();
        services.AddScoped<IDeployEnvironmentAccessService, GiteaDeployEnvironmentAccessService>();
        services.RegisterSettingsSingleton<ApiKeySettings>(configuration);
        services.AddSingleton<IGitServerAuthHeadersProvider, GiteaAuthHeadersProvider>();
        services.RegisterSettingsSingleton<CustomTemplateSettings>(configuration);

        return services;
    }

    public static IServiceCollection RegisterDatamodeling(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.AddTransient<IXmlSchemaToJsonSchemaConverter, XmlSchemaToJsonSchemaConverter>();
        services.AddTransient<IJsonSchemaToXmlSchemaConverter, JsonSchemaToXmlSchemaConverter>();
        services.AddTransient<IJsonSchemaNormalizer, JsonSchemaNormalizer>();
        services.AddTransient<IModelMetadataToCsharpConverter, JsonMetadataToCsharpConverter>();
        services.RegisterSettings<CSharpGenerationSettings>(configuration);
        services.AddTransient<IJsonSchemaValidator, AltinnJsonSchemaValidator>();
        services.AddTransient<IModelNameValidator, ModelNameValidator>();
        RegisterXsdKeywords();
        return services;
    }
}
