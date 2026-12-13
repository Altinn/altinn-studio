using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Rules ordered by the app documents they consume.</summary>
internal sealed class AppMigrations(UpgradeApp app, CSharpMigrations source)
{
    private readonly string _projectFolder = app.Root;
    private readonly string _projectFile = app.ProjectFile;
    private readonly string _appFolder = Path.GetDirectoryName(app.ProjectFile) ?? app.ProjectFile;

    public IEnumerable<Migration> BeforeLayouts()
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.serviceTaskElements",
            "Service task elements",
            _ => ServiceTaskElementMigration.Plan(_projectFolder),
            cleanMessage: "No built-in service task type on a bpmn:task element"
        );
        yield return Migration.Define(
            "app.maskinportenSettingsSection",
            "Maskinporten settings and scopes",
            _ => MaskinportenScopeInventory.Inspect(scanner, _projectFolder),
            cleanMessage: "No obsolete MaskinportenSettings configuration and no Maskinporten scopes found"
        );
        yield return Migration.Define(
            "app.settings",
            "App settings",
            context => AppSettingsMigration.Plan(_appFolder, context.CancellationToken),
            cleanMessage: "No obsolete configuration settings"
        );
        yield return Migration.CheckSource(
            "app.appFileNameCase",
            "App file name casing",
            _ => new AppFileNameCaseDetector(_appFolder).Detect(),
            cleanMessage: "App file and folder names match the names v9 reads"
        );
        yield return Migration.Define(
            "app.launchSettings",
            "Launch settings",
            context => LaunchSettingsMigration.Plan(_projectFolder, _projectFile, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.textResourceKeys",
            "Renamed text keys",
            context => TextResourceKeyMigration.Plan(_projectFolder, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.validationDescriptionTextKeys",
            "Validation issue text keys",
            context => source.ValidationTextKeys(_projectFolder, context.CancellationToken),
            cleanMessage: "No validation issue sets Description to a text key or next to CustomTextKey"
        );
    }

    internal static IEnumerable<Migration> LayoutSettings(string projectFolder)
    {
        yield return Migration.Define(
            "app.requiredIndicatorTexts",
            "Required field marker texts",
            _ => RequiredIndicatorTextMigration.Plan(projectFolder),
            cleanMessage: "No overrides of form_filler.required_label found"
        );
        yield return Migration.Define(
            "app.calculationLists",
            "Calculations",
            _ => CalculationListMigration.Plan(projectFolder),
            cleanMessage: "No calculations keyed by field"
        );
    }

    public IEnumerable<Migration> AfterLayouts(RestoredApi? api, Migration? restore)
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.subformPdfConfig",
            "Subform PDF tasks",
            context => SubformPdfConfigMigration.Plan(_projectFolder, context.CancellationToken),
            cleanMessage: "No subform PDF tasks to migrate"
        );
        yield return Migration.Define(
            "app.invalidValidationMasks",
            "Invalid input validation lists",
            context =>
                InvalidValidationMaskMigration.Plan(_projectFolder, context.CancellationToken, settingsOnly: true)
        );
        yield return Migration.Define(
            "app.indexCshtml",
            "Index.cshtml",
            context => new IndexCshtmlMigrator(_projectFolder).Plan(context.CancellationToken)
        ) with
        {
            AnalyzeIfBlocked = IndexCshtmlMigrator.InspectSource,
        };
        yield return Migration.Define(
            "app.serviceTaskPages",
            "Service task pages",
            context => ServiceTaskPageMigration.Plan(context.Files),
            cleanMessage: "No service task lists a page"
        );
        yield return Migration.Define(
            "app.navigationValidation",
            "Navigation validation",
            _ => new NavigationValidationAdvisor(_projectFolder).Analyze(),
            cleanMessage: "No navigation validation changes need review"
        );
        yield return Migration.Define(
            "app.dataTypeTaskIds",
            "Data type taskIds",
            async context => DataTypeTaskIdsMigration.Plan(await context.Files.ReadMetadata(context.CancellationToken)),
            cleanMessage: "No data type has a taskId"
        ) with
        {
            AnalyzeIfBlocked = async (files, token) =>
                DataTypeTaskIdsMigration.Plan(await files.ReadMetadata(token), canEdit: false).Findings,
        };
        yield return Migration.Define(
            "app.pdfServiceTasks",
            "PDF service tasks",
            context =>
                new PdfServiceTaskMigration.PdfServiceTaskMigrator(context.Files, scanner.PristineView).Plan(
                    context.CancellationToken
                ),
            cleanMessage: "No enablePdfCreation flags remain"
        ) with
        {
            AnalyzeIfBlocked = PdfServiceTaskMigration.PdfServiceTaskMigrator.InspectSource,
        };
        yield return Migration.Define(
            "app.serviceOwnerPolicy",
            "Service-owner policy",
            _ => new PolicyMigration.ServiceOwnerPolicyMigrator(_projectFolder).Plan(),
            cleanMessage: "policy.xml already grants the service owner the required process-transition rights"
        );
        yield return Migration.Define(
            "app.eFormidlingServiceTasks",
            "eFormidling service tasks",
            context => new EFormidlingServiceTaskMigration.EFormidlingServiceTaskMigrator(context.Files).Plan(),
            cleanMessage: "No legacy eFormidling configuration remains"
        );
        yield return Migration.Define(
            "app.insertedServiceTaskPolicy",
            "User access to inserted service tasks",
            _ => new PolicyMigration.InsertedServiceTaskPolicyMigrator(_projectFolder).Plan(),
            cleanMessage: "No user rule needs extending to the inserted service tasks"
        );
        yield return Migration.CheckSource(
            "app.feedbackTasksBehindServiceTasks",
            "Feedback tasks",
            _ => new ProcessAdvisories.FeedbackAfterServiceTaskAdvisor(_projectFolder).Analyze(),
            cleanMessage: "No feedback tasks found"
        );
        yield return Migration.Define(
            "app.onProcessEndConfirm",
            "Confirmation at process end",
            _ => OnProcessEndConfirmMigration.Plan(_projectFolder),
            cleanMessage: "No eFormidling or Fiks Arkiv task confirmed instances in v8"
        );
        yield return Migration.CheckSource(
            "app.customTaskTypes",
            "Custom task types",
            _ => ProcessAdvisories.CustomTaskTypeAdvisor.Analyze(_projectFolder),
            cleanMessage: "No custom task types in the process"
        );
        yield return Migration.Define(
            "app.removeHiddenDataSetting",
            "Hidden data removal",
            context => RemoveHiddenDataSettingMigration.Plan(_projectFolder, _appFolder, context.CancellationToken),
            cleanMessage: "No hidden fields hold data, or RemoveHiddenData is already set"
        );
        yield return Migration.Define(
            "app.fiksArkivSettings",
            "Fiks Arkiv settings",
            _ => new FiksArkivSettingsMigration.FiksArkivSettingsMigrator(_projectFolder).Plan(),
            cleanMessage: "No Fiks Arkiv settings to migrate"
        );
        yield return Migration.Define(
            "app.allowedContributors",
            "allowedContributors spelling",
            async context =>
                AllowedContributorsMigration.Plan(await context.Files.ReadMetadata(context.CancellationToken)),
            cleanMessage: "No allowedContributers to rename"
        );
        yield return Migration.Define(
            "app.generatedFileContentTypes",
            "Content types for generated files",
            context => GeneratedFileContentTypesMigration.Plan(context.Files, context.CancellationToken),
            cleanMessage: "The data types for generated files accept their content types"
        );
        var schemas = Migration.Define(
            "app.schemaRefs",
            "Schema references",
            context => SchemaRefMigration.Plan(_projectFolder, api, context.CancellationToken)
        ) with
        {
            AnalyzeIfBlocked = (_, _) =>
                Task.FromResult<IReadOnlyList<UpgradeFinding>>([SchemaRefMigration.NoTargetVersion()]),
        };
        yield return schemas.Requires(restore);
    }
}
