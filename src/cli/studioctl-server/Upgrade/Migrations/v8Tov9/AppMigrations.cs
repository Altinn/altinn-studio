using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Rules ordered by the app documents they consume.</summary>
internal sealed class AppMigrations(UpgradeApp app, CSharpMigrations source)
{
    private readonly string _appFolder = Path.GetDirectoryName(app.ProjectFile) ?? app.ProjectFile;

    public IEnumerable<Migration> BeforeLayouts()
    {
        var scanner = source.Scanner;
        // Before every rule that reads the process (the service task elements, Maskinporten scopes, PDF,
        // eFormidling and Fiks Arkiv rules, the feedback task check), so they see these tasks with the type v9 gives them.
        yield return Migration.Define(
            "app.legacyTaskTypes",
            "Tasks without a task type",
            _ => LegacyTaskTypeAttributeMigration.Plan(app.Root),
            cleanMessage: "Every task has a task type"
        );
        yield return Migration.Define(
            "app.serviceTaskElements",
            "Service task elements",
            _ => ServiceTaskElementMigration.Plan(app.Root),
            cleanMessage: "No built-in service task type on a bpmn:task element"
        );
        yield return Migration.Check(
            "app.maskinportenSettingsSection",
            "Maskinporten settings and scopes",
            _ => MaskinportenScopeInventory.Inspect(scanner, app.Root),
            cleanMessage: "No obsolete MaskinportenSettings configuration and no Maskinporten scopes found"
        );
        yield return Migration.Define(
            "app.settings",
            "App settings",
            context => AppSettingsMigration.Plan(_appFolder, context.CancellationToken),
            cleanMessage: "No obsolete configuration settings"
        );
        yield return Migration.Check(
            "app.appFileNameCase",
            "App file name casing",
            _ => new AppFileNameCaseDetector(_appFolder).Detect(),
            cleanMessage: "App file and folder names match the names v9 reads"
        );
        yield return Migration.Define(
            "app.launchSettings",
            "Launch settings",
            context => LaunchSettingsMigration.Plan(app.Root, app.ProjectFile, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.textResourceKeys",
            "Renamed text keys",
            context => TextResourceKeyMigration.Plan(app.Root, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.validationDescriptionTextKeys",
            "Validation issue text keys",
            context => source.ValidationTextKeys(app.Root, context.CancellationToken),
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
            context => SubformPdfConfigMigration.Plan(app.Root, context.CancellationToken),
            cleanMessage: "No subform PDF tasks to migrate"
        );
        yield return Migration.Define(
            "app.invalidValidationMasks",
            "Invalid input validation lists",
            context => InvalidValidationMaskMigration.Plan(app.Root, context.CancellationToken, settingsOnly: true)
        );
        yield return Migration.Define(
            "app.indexCshtml",
            "Index.cshtml",
            context => new IndexCshtmlMigrator(app.Root).Plan(context.CancellationToken)
        ) with
        {
            AnalyzeIfBlocked = IndexCshtmlMigrator.InspectSource,
        };
        yield return Migration.Define(
            "app.serviceTaskPages",
            "Service task pages",
            context => ServiceTaskPageMigration.Plan(context.App),
            cleanMessage: "No service task lists a page"
        );
        yield return Migration.Check(
            "app.navigationValidation",
            "Navigation validation",
            _ => new NavigationValidationAdvisor(app.Root).Analyze(),
            cleanMessage: "No navigation validation changes need review"
        );
        yield return Migration.Define(
            "app.dataTypeTaskIds",
            "Data type taskIds",
            async context =>
                DataTypeTaskIdsMigration.Plan(await context.App.Read(AppPaths.Metadata, context.CancellationToken)),
            cleanMessage: "No data type has a taskId"
        ) with
        {
            AnalyzeIfBlocked = async (files, token) =>
                DataTypeTaskIdsMigration.Plan(await files.Read(AppPaths.Metadata, token), canEdit: false).Findings,
        };
        yield return Migration.Define(
            "app.pdfServiceTasks",
            "PDF service tasks",
            context =>
                new PdfServiceTaskMigration.PdfServiceTaskMigrator(context.App, scanner.PristineView).Plan(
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
            _ => new PolicyMigration.ServiceOwnerPolicyMigrator(app.Root).Plan(),
            cleanMessage: "policy.xml already grants the service owner the required process-transition rights"
        );
        yield return Migration.Define(
            "app.eFormidlingServiceTasks",
            "eFormidling service tasks",
            context => new EFormidlingServiceTaskMigration.EFormidlingServiceTaskMigrator(context.App).Plan(),
            cleanMessage: "No legacy eFormidling configuration remains"
        );
        yield return Migration.Define(
            "app.insertedServiceTaskPolicy",
            "User access to inserted service tasks",
            _ => new PolicyMigration.InsertedServiceTaskPolicyMigrator(app.Root).Plan(),
            cleanMessage: "No user rule needs extending to the inserted service tasks"
        );
        // After the PDF and eFormidling migrations, so it can name a gateway after a service task they inserted.
        yield return Migration.Define(
            "app.gatewayActionGateways",
            "Gateways after service tasks",
            _ => ProcessRewiring.GatewayActionGatewayMigration.Plan(app.Root),
            cleanMessage: "No gateway routes on gatewayAction after a pdf, subformPdf or eFormidling task"
        );
        yield return Migration.Define(
            "app.fiksArkivFeedbackTasks",
            "Feedback tasks after Fiks Arkiv",
            _ => ProcessRewiring.FiksArkivFeedbackTaskMigration.Plan(app.Root),
            cleanMessage: "No feedback task to remove after a Fiks Arkiv task"
        );
        yield return Migration.Check(
            "app.feedbackTasksBehindServiceTasks",
            "Feedback tasks",
            _ => new ProcessAdvisories.FeedbackAfterServiceTaskAdvisor(app.Root).Analyze(),
            cleanMessage: "No feedback tasks found"
        );
        yield return Migration.Define(
            "app.onProcessEndConfirm",
            "Confirmation at process end",
            _ => OnProcessEndConfirmMigration.Plan(app.Root),
            cleanMessage: "No eFormidling or Fiks Arkiv task confirmed instances in v8"
        );
        yield return Migration.Check(
            "app.customTaskTypes",
            "Custom task types",
            _ => ProcessAdvisories.CustomTaskTypeAdvisor.Analyze(app.Root),
            cleanMessage: "No custom task types in the process"
        );
        yield return Migration.Define(
            "app.removeHiddenDataSetting",
            "Hidden data removal",
            context => RemoveHiddenDataSettingMigration.Plan(app.Root, _appFolder, context.CancellationToken),
            cleanMessage: "No hidden fields hold data, or RemoveHiddenData is already set"
        );
        yield return Migration.Define(
            "app.fiksArkivSettings",
            "Fiks Arkiv settings",
            _ => new FiksArkivSettingsMigration.FiksArkivSettingsMigrator(app.Root).Plan(),
            cleanMessage: "No Fiks Arkiv settings to migrate"
        );
        yield return Migration.Define(
            "app.allowedContributors",
            "allowedContributors spelling",
            async context =>
                AllowedContributorsMigration.Plan(await context.App.Read(AppPaths.Metadata, context.CancellationToken)),
            cleanMessage: "No allowedContributers to rename"
        );
        yield return Migration.Define(
            "app.generatedFileContentTypes",
            "Content types for generated files",
            context => GeneratedFileContentTypesMigration.Plan(context.App, context.CancellationToken),
            cleanMessage: "The data types for generated files accept their content types"
        );
        var schemas = Migration.Define(
            "app.schemaRefs",
            "Schema references",
            context => SchemaRefMigration.Plan(app.Root, api, context.CancellationToken)
        ) with
        {
            AnalyzeIfBlocked = (_, _) =>
                Task.FromResult<IReadOnlyList<UpgradeFinding>>([SchemaRefMigration.NoTargetVersion()]),
        };
        yield return schemas.Requires(restore);
    }
}
