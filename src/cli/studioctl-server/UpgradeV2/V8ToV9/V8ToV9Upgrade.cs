using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>The upgrade of a forms app from v8 to v9 of the app library.</summary>
internal sealed class V8ToV9Upgrade : IUpgrade
{
    public Task<Finding?> Preflight(string appFolder, CancellationToken token) => Task.FromResult<Finding?>(null);

    public Finding? Unsupported(AppDescription source) => null;

    public IReadOnlyList<IMigration> Migrations(AppDescription source) =>
        [
            new ProjectFramework(),
            new RemovedPackage(
                "project.swashbuckle",
                "Swashbuckle package",
                "Swashbuckle.AspNetCore",
                "Altinn.App.Api brings it in v9, at the version it needs."
            ),
            new RemovedPackage(
                "project.loggingDebug",
                "Logging.Debug package",
                "Microsoft.Extensions.Logging.Debug",
                "The framework v9 runs on has the debug logger, and the package's own does not build beside it."
            ),
            new ImplicitUsings(),
            // After RemovedPackage so removed packages are not checked.
            new PackagesForV9(),
            new PackageFloors(),
            new UnusedPdfFormatters(),
            new MovedNamespaces(
                "csharp.openApiNamespace",
                "OpenAPI namespace",
                FormsAppFiles.Program,
                ("Microsoft.OpenApi.Models", "Microsoft.OpenApi")
            ),
            new MovedNamespaces(
                "csharp.serviceTaskNamespace",
                "IServiceTask namespace",
                FormsAppFiles.Code,
                ("Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks", "Altinn.App.Core.Features.Process")
            ),
            // Before the eFormidling namespaces move. Receiver is then in a namespace v8 does not have, and the
            // compiler no longer finds the methods that implement the receivers.
            new EFormidlingHookSignatures(),
            // The client for eFormidling is part of Altinn.App.Core in v9. Altinn.EFormidlingClient.Extensions has no
            // namespace to move to.
            new MovedNamespaces(
                "csharp.eFormidlingClientNamespaces",
                "eFormidling client namespaces",
                FormsAppFiles.Code,
                ("Altinn.Common.EFormidlingClient", "Altinn.App.Core.EFormidling.Interface"),
                ("Altinn.Common.EFormidlingClient.Configuration", "Altinn.App.Core.EFormidling.Configuration"),
                ("Altinn.Common.EFormidlingClient.Models", "Altinn.App.Core.EFormidling.Models"),
                ("Altinn.Common.EFormidlingClient.Models.SBD", "Altinn.App.Core.EFormidling.Models.SBD")
            ),
            new EFormidlingRegistration(),
            new CancellationTokenParameters(),
            new CorrespondenceApis(),
            new PlatformHttpExceptionApis(),
            new NotificationClients(),
            new ExclusiveGatewaySignature(),
            new ProcessTaskLifecycle(),
            new AsyncSuffixApis(),
            // After the Async suffix migration, which rewrites the calls of RemoveHiddenData that v8 made
            // synchronously. This one leaves those calls to it.
            new RemovedArguments(),
            new MisspelledApis(),
            new MovedNamespaces(
                "csharp.fileAnalysisNamespace",
                "FileAnalysis namespace",
                FormsAppFiles.Code,
                ("Altinn.App.Core.Features.FileAnalyzis", "Altinn.App.Core.Features.FileAnalysis")
            ),
            new RemovedTextService(),
            new AppMetadataProperties(),
            new AppResourcesParameterNames(),
            new RedundantUsings(),
            new RemovedApis(),
            new Application(),
            new DataTypes(),
            new TextResources(),
            new ProcessTasks(),
            new LayoutComponents(),
            new RuleConfigurations(),
            new PolicyRules(),
            new Calculations(),
            // Before every migration that reads the tasks of the process, so that they read them as v9 does.
            new LegacyTaskTypes(),
            new ServiceTaskElements(),
            new ObsoletePathSettings(),
            new ObsoleteSettings(),
            new LaunchSettings(),
            new TextResourceKeys(),
            // After the renaming of text keys, so that a description moves to the key its text has now.
            new ValidationTextKeys(),
            new RequiredIndicatorTexts(),
            new OrganizationLookups(),
            new BindingNames(),
            new Datepickers(),
            new Headings(),
            new FileUploadsWithTags(),
            new ComponentFormProperties(),
            new OptionSources(),
            new UnreadLayoutProperties(),
            new GridXl(),
            new SaveWhileTyping(),
            new BackButtons(),
            new InvalidValidations(),
            new DeprecatedLayoutProperties(),
            new ConditionalRendering(),
            new OptionalIndicators(),
            new CalculationLists(),
            // Before the rule files are deleted.
            new DataProcessing(),
            new RuleFiles(),
            new TaskFolders(),
            new DataTypeTaskIds(),
            new ServiceOwnerPolicy(),
            // After the migrations that put PDF and eFormidling service tasks into the process.
            new InsertedServiceTaskPolicy(),
            new FeedbackTasksBehindServiceTasks(),
            new ConfirmationAtProcessEnd(),
            new CustomTaskTypes(),
            new FiksArkivSettings(),
            new AllowedContributors(),
            new GeneratedFileContentTypes(),
        ];

    public Finding? Verify(AppDescription before, AppDescription after) => null;
}
