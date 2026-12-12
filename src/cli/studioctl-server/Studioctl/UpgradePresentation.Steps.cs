using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private sealed record StepText(
        string Name,
        string CleanMessage,
        UpgradeMessageStatus CleanStatus = UpgradeMessageStatus.Skip
    );

    // Preserve the existing CLI transcript independently of how the planner batches or orders work.
    private static StepText Labels(string id) =>
        id switch
        {
            "app.allowedContributors" => new("allowedContributors spelling", "No allowedContributers to rename"),
            "app.appFileNameCase" => new("App file name casing", "App file and folder names match the names v9 reads"),
            "app.calculationLists" => new("Calculations", "No calculations keyed by field"),
            "app.customTaskTypes" => new("Custom task types", "No custom task types in the process"),
            "app.dataTypeTaskIds" => new("Data type taskIds", "No data type has a taskId"),
            "app.eFormidlingServiceTasks" => new(
                "eFormidling service tasks",
                "No legacy eFormidling configuration remains",
                UpgradeMessageStatus.Ok
            ),
            "app.feedbackTasksBehindServiceTasks" => new("Feedback tasks", "No feedback tasks found"),
            "app.fiksArkivSettings" => new("Fiks Arkiv settings", "No Fiks Arkiv settings to migrate"),
            "app.generatedFileContentTypes" => new(
                "Content types for generated files",
                "The data types for generated files accept their content types"
            ),
            "app.indexCshtml" => new("Index.cshtml", "No changes"),
            "app.insertedServiceTaskPolicy" => new(
                "User access to inserted service tasks",
                "No user rule needs extending to the inserted service tasks",
                UpgradeMessageStatus.Ok
            ),
            "app.invalidValidationMasks" => new("Invalid input validation lists", "No changes"),
            "app.launchSettings" => new("Launch settings", "No changes"),
            "app.maskinportenSettingsSection" => new(
                "Maskinporten settings and scopes",
                "No obsolete MaskinportenSettings configuration and no Maskinporten scopes found"
            ),
            "app.navigationValidation" => new("Navigation validation", "No navigation validation changes need review"),
            "app.onProcessEndConfirm" => new(
                "Confirmation at process end",
                "No eFormidling or Fiks Arkiv task confirmed instances in v8"
            ),
            "app.pdfServiceTasks" => new(
                "PDF service tasks",
                "No enablePdfCreation flags remain",
                UpgradeMessageStatus.Ok
            ),
            "app.removeHiddenDataSetting" => new(
                "Hidden data removal",
                "No hidden fields hold data, or RemoveHiddenData is already set"
            ),
            "app.requiredIndicatorTexts" => new(
                "Required field marker texts",
                "No overrides of form_filler.required_label found"
            ),
            "app.schemaRefs" => new("Schema references", "No changes"),
            "app.serviceOwnerPolicy" => new(
                "Service-owner policy",
                "policy.xml already grants the service owner the required process-transition rights",
                UpgradeMessageStatus.Ok
            ),
            "app.serviceTaskElements" => new(
                "Service task elements",
                "No built-in service task type on a bpmn:task element"
            ),
            "app.serviceTaskPages" => new("Service task pages", "No service task lists a page"),
            "app.settings" => new("App settings", "No obsolete configuration settings"),
            "app.subformPdfConfig" => new("Subform PDF tasks", "No subform PDF tasks to migrate"),
            "app.textResourceKeys" => new("Renamed text keys", "No changes"),
            "app.validationDescriptionTextKeys" => new(
                "Validation issue text keys",
                "No validation issue sets Description to a text key or next to CustomTextKey"
            ),
            "csharp.analysis" => new("Semantic analysis", "No changes"),
            "csharp.appMetadataProperties" => new("IAppMetadata properties", "No IAppMetadata method calls in use"),
            "csharp.appResourcesParameterNames" => new(
                "IAppResources parameter names",
                "No IAppResources calls pass the model parameter by its old name"
            ),
            "csharp.asyncSuffixApis" => new("Async suffix", "No renamed Async SDK methods in use"),
            "csharp.cancellationTokenParameters" => new(
                "CancellationToken parameters",
                $"No {string.Join(" or ", CancellationTokenParameterMigration.InterfaceNames)} implementations to update"
            ),
            "csharp.correspondenceApis" => new("Correspondence APIs", "No removed Correspondence APIs in use"),
            "csharp.eFormidlingClientNamespaces" => new("eFormidling client namespaces", "No changes"),
            "csharp.eFormidlingHookSignatures" => new(
                "eFormidling metadata and receivers",
                $"No {string.Join(" or ", EFormidlingHookSignatureMigration.InterfaceNames)} implementations to update"
            ),
            "csharp.eFormidlingRegistration" => new(
                "eFormidling registration",
                "No v8 eFormidling registration in use"
            ),
            "csharp.encoding" => new("C# source files", "All C# sources use UTF-8"),
            "csharp.exclusiveGatewaySignature" => new(
                "IProcessExclusiveGateway signature",
                "No IProcessExclusiveGateway implementations to update"
            ),
            "csharp.fileAnalysisNamespace" => new("FileAnalysis namespace", "No changes"),
            "csharp.knownScenarios" => new("Known scenarios", "No code matches a known scenario"),
            "csharp.misspelledApis" => new("Misspelled APIs", "No renamed SDK API spellings in use"),
            "csharp.names" => new("Generated type names", "No generated references to simplify"),
            "csharp.notificationClients" => new(
                "Notification clients",
                "No obsolete email or SMS notification clients in use"
            ),
            "csharp.openApiNamespace" => new("OpenAPI namespace", "No changes"),
            "csharp.platformHttpExceptionApis" => new(
                "PlatformHttpException APIs",
                "No changed PlatformHttpException APIs in use"
            ),
            "csharp.previewPipelines" => new(
                "Pipelines from an earlier v9 preview",
                "No pipelines from an earlier v9 preview to update"
            ),
            "csharp.processTaskLifecycle" => new(
                "IProcessTask lifecycle stages",
                "No IProcessTask lifecycle members to update"
            ),
            "csharp.removeRedundantUsingDirectives" => new("Redundant using directives", "No changes"),
            "csharp.removeUnusedPdfFormatters" => new(
                "Unused IPdfFormatter",
                "No IPdfFormatter implementations that can be removed safely"
            ),
            "csharp.removedApis" => new("Removed v9 C# APIs", "No removed or changed v9 C# APIs in use"),
            "csharp.serviceTaskNamespace" => new("IServiceTask namespace", "No changes"),
            "csharp.textService" => new("IText/TextClient", "No IText/TextClient usages to migrate"),
            "git.staging" => new("Staging changes", "No changes"),
            "layouts.calculations" => new("Calculations and data processors", "No calculations to convert"),
            "layouts.cleanup" => new("Legacy rule files", "No legacy rule files found to cleanup"),
            "layouts.documents" => new("Layout files", "No v9 layout changes found"),
            "layouts.markers" => new(
                "Required and optional field markers",
                "No redundant labelSettings.optionalIndicator settings found"
            ),
            "layouts.pages" => new("Layout files", "No v9 layout changes found"),
            "layouts.tasks" => new("Task-folder UI settings", "No layout-sets.json found"),
            "project.assemblyName" => new("Assembly name", "No changes"),
            "project.dependencies" => new(
                "NuGet downgrades",
                "No package downgrades against the v9 dependency floors",
                UpgradeMessageStatus.Ok
            ),
            "project.dependentProjects" => new("Dependent projects", "No changes"),
            "project.dockerfile" => new("Dockerfile", "No changes"),
            "project.framework" => new("Project file", "No changes"),
            "project.implicitUsings" => new("Implicit usings", "No changes"),
            "project.loggingDebug" => new(
                "Logging.Debug package",
                "No Microsoft.Extensions.Logging.Debug package reference"
            ),
            "project.sourceVersion" => new("Source package version", "No changes"),
            "project.swashbuckle" => new("Swashbuckle package", "No Swashbuckle.AspNetCore package reference"),
            "settings.dataResponse" => new(
                "JsonObjectInDataResponse feature flag",
                "No JsonObjectInDataResponse feature flag in the appsettings files"
            ),
            "settings.enforceTaskId" => new(
                "EnforceDataTypeTaskId setting",
                "No AppSettings:EnforceDataTypeTaskId in the appsettings files"
            ),
            "settings.hostName" => new(
                "GeneralSettings host name",
                "No GeneralSettings:HostName in the appsettings files"
            ),
            "settings.paths" => new("Removed AppSettings keys", "No removed AppSettings keys in the appsettings files"),
            "settings.unreadable" => new("Unchecked settings", ""),
            _ => new(id, "No changes"),
        };
}
