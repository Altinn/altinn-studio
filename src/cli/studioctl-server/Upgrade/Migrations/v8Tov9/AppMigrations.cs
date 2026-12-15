using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Rules ordered by the app documents they consume.</summary>
internal sealed class AppMigrations(UpgradeApp app, CSharpMigrations source)
{
    public IEnumerable<Migration> BeforeLayouts()
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.serviceTaskElements",
            "Service task elements",
            context => ServiceTaskElementMigration.Plan(app, context.CancellationToken),
            cleanMessage: "No built-in service task type on a bpmn:task element"
        );
        yield return Migration.Check(
            "app.maskinportenSettingsSection",
            "Maskinporten settings and scopes",
            files => MaskinportenScopeInventory.Inspect(scanner, files),
            cleanMessage: "No obsolete MaskinportenSettings configuration and no Maskinporten scopes found"
        );
        yield return Migration.Define(
            "app.settings",
            "App settings",
            context => AppSettingsMigration.Plan(context.App, context.CancellationToken),
            cleanMessage: "No obsolete configuration settings"
        );
        yield return Migration.Check(
            "app.appFileNameCase",
            "App file name casing",
            files => new AppFileNameCaseDetector(files).Detect(),
            cleanMessage: "App file and folder names match the names v9 reads"
        );
        yield return Migration.Define(
            "app.launchSettings",
            "Launch settings",
            context => LaunchSettingsMigration.Plan(context.App, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.textResourceKeys",
            "Renamed text keys",
            context => TextResourceKeyMigration.Plan(context.App, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.validationDescriptionTextKeys",
            "Validation issue text keys",
            context => source.ValidationTextKeys(context.CancellationToken),
            cleanMessage: "No validation issue sets Description to a text key or next to CustomTextKey"
        );
    }

    internal static IEnumerable<Migration> LayoutSettings(UpgradeApp app)
    {
        yield return Migration.Define(
            "app.requiredIndicatorTexts",
            "Required field marker texts",
            context => RequiredIndicatorTextMigration.Plan(app, context.CancellationToken),
            cleanMessage: "No overrides of form_filler.required_label found"
        );
        yield return Migration.Define(
            "app.calculationLists",
            "Calculations",
            context => CalculationListMigration.Plan(app, context.CancellationToken),
            cleanMessage: "No calculations keyed by field"
        );
    }

    public IEnumerable<Migration> AfterLayouts(RestoredApi? api, Migration? restore)
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.subformPdfConfig",
            "Subform PDF tasks",
            context => SubformPdfConfigMigration.Plan(context.App, context.CancellationToken),
            cleanMessage: "No subform PDF tasks to migrate"
        );
        yield return Migration.Define(
            "app.invalidValidationMasks",
            "Invalid input validation lists",
            context => InvalidValidationMaskMigration.Plan(context.App, context.CancellationToken, settingsOnly: true)
        );
        yield return Migration.Define(
            "app.indexCshtml",
            "Index.cshtml",
            context => IndexCshtmlMigrator.Plan(context.App, context.CancellationToken)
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
            files => new NavigationValidationAdvisor(files).Analyze(),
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
            context => new PolicyMigration.ServiceOwnerPolicyMigrator(context.App).Plan(context.CancellationToken),
            cleanMessage: "policy.xml already grants the service owner the required process-transition rights"
        );
        yield return Migration.Define(
            "app.eFormidlingServiceTasks",
            "eFormidling service tasks",
            context =>
                new EFormidlingServiceTaskMigration.EFormidlingServiceTaskMigrator(context.App).Plan(
                    context.CancellationToken
                ),
            cleanMessage: "No legacy eFormidling configuration remains"
        );
        yield return Migration.Define(
            "app.insertedServiceTaskPolicy",
            "User access to inserted service tasks",
            context =>
                new PolicyMigration.InsertedServiceTaskPolicyMigrator(context.App).Plan(context.CancellationToken),
            cleanMessage: "No user rule needs extending to the inserted service tasks"
        );
        yield return Migration.Check(
            "app.feedbackTasksBehindServiceTasks",
            "Feedback tasks",
            files => new ProcessAdvisories.FeedbackAfterServiceTaskAdvisor(files).Analyze(),
            cleanMessage: "No feedback tasks found"
        );
        yield return Migration.Define(
            "app.onProcessEndConfirm",
            "Confirmation at process end",
            context => OnProcessEndConfirmMigration.Plan(context.App, context.CancellationToken),
            cleanMessage: "No eFormidling or Fiks Arkiv task confirmed instances in v8"
        );
        yield return Migration.Check(
            "app.customTaskTypes",
            "Custom task types",
            files => ProcessAdvisories.CustomTaskTypeAdvisor.Analyze(files),
            cleanMessage: "No custom task types in the process"
        );
        yield return Migration.Define(
            "app.removeHiddenDataSetting",
            "Hidden data removal",
            context => RemoveHiddenDataSettingMigration.Plan(context.App, context.CancellationToken),
            cleanMessage: "No hidden fields hold data, or RemoveHiddenData is already set"
        );
        yield return Migration.Define(
            "app.fiksArkivSettings",
            "Fiks Arkiv settings",
            context =>
                new FiksArkivSettingsMigration.FiksArkivSettingsMigrator(context.App).Plan(context.CancellationToken),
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
            context => SchemaRefMigration.Plan(context.App, api, context.CancellationToken)
        ) with
        {
            AnalyzeIfBlocked = (_, _) =>
                Task.FromResult<IReadOnlyList<UpgradeFinding>>([SchemaRefMigration.NoTargetVersion()]),
        };
        yield return schemas.Requires(restore);
    }
}
