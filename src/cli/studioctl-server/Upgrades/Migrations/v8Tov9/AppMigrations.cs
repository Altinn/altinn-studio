using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>Rules ordered by the app documents they consume.</summary>
internal sealed class AppMigrations(string projectFolder, string projectFile, CSharpMigrations source)
{
    private readonly string _appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;

    public IEnumerable<Migration> BeforeLayouts()
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.serviceTaskElements",
            context => ServiceTaskElementMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.maskinportenSettingsSection",
            _ => MaskinportenScopeInventory.Inspect(scanner, projectFolder)
        );
        yield return Migration.Define(
            "app.settings",
            context => AppSettingsMigration.Plan(_appFolder, context.CancellationToken)
        );
        yield return Migration.CheckSource(
            "app.appFileNameCase",
            _ => new AppFileNameCaseDetector(_appFolder).Detect()
        );
        yield return Migration.Define(
            "app.launchSettings",
            context => LaunchSettingsMigration.Plan(projectFolder, projectFile, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.textResourceKeys",
            context => TextResourceKeyMigration.Plan(projectFolder, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.validationDescriptionTextKeys",
            context => source.ValidationTextKeys(projectFolder, context.CancellationToken)
        );
    }

    internal static IEnumerable<Migration> LayoutSettings(string projectFolder)
    {
        yield return Migration.Define(
            "app.requiredIndicatorTexts",
            context => RequiredIndicatorTextMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.calculationLists",
            context => CalculationListMigration.Migrate(projectFolder, context.Edits)
        );
    }

    public IEnumerable<Migration> AfterLayouts(string? appPackageVersion, Migration? restore)
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.subformPdfConfig",
            context => SubformPdfConfigMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.invalidValidationMasks",
            context => InvalidValidationMaskMigration.Plan(projectFolder, context.CancellationToken, settingsOnly: true)
        );
        yield return Migration.Define(
            "app.indexCshtml",
            context => new IndexCshtmlMigrator(projectFolder).Plan(context.CancellationToken)
        ) with
        {
            AnalyzeIfBlocked = IndexCshtmlMigrator.InspectSource,
        };
        yield return Migration.Define(
            "app.serviceTaskPages",
            context => ServiceTaskPageMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.navigationValidation",
            _ => new NavigationValidationAdvisor(projectFolder).Analyze()
        );
        yield return Migration.Define(
            "app.dataTypeTaskIds",
            async context => DataTypeTaskIdsMigration.Plan(await context.Files.ReadMetadata(context.CancellationToken))
        ) with
        {
            AnalyzeIfBlocked = async (files, token) =>
                DataTypeTaskIdsMigration.Plan(await files.ReadMetadata(token), canEdit: false).Findings,
        };
        yield return Migration.Define(
            "app.pdfServiceTasks",
            context =>
                new PdfServiceTaskMigration.PdfServiceTaskMigrator(context.Files, scanner.PristineView).Migrate(
                    context.Edits,
                    context.CancellationToken
                )
        ) with
        {
            AnalyzeIfBlocked = PdfServiceTaskMigration.PdfServiceTaskMigrator.InspectSource,
        };
        yield return Migration.Define(
            "app.serviceOwnerPolicy",
            context => new PolicyMigration.ServiceOwnerPolicyMigrator(projectFolder).Migrate(context.Edits)
        );
        yield return Migration.Define(
            "app.eFormidlingServiceTasks",
            context =>
                new EFormidlingServiceTaskMigration.EFormidlingServiceTaskMigrator(projectFolder).Migrate(context.Edits)
        );
        yield return Migration.Define(
            "app.insertedServiceTaskPolicy",
            context => new PolicyMigration.InsertedServiceTaskPolicyMigrator(projectFolder).Migrate(context.Edits)
        );
        yield return Migration.CheckSource(
            "app.feedbackTasksBehindServiceTasks",
            _ => new ProcessAdvisories.FeedbackAfterServiceTaskAdvisor(projectFolder).Analyze()
        );
        yield return Migration.Define(
            "app.onProcessEndConfirm",
            context => OnProcessEndConfirmMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.CheckSource(
            "app.customTaskTypes",
            _ => ProcessAdvisories.CustomTaskTypeAdvisor.Analyze(projectFolder)
        );
        yield return Migration.Define(
            "app.removeHiddenDataSetting",
            context => RemoveHiddenDataSettingMigration.Plan(projectFolder, _appFolder, context.CancellationToken)
        );
        yield return Migration.Define(
            "app.fiksArkivSettings",
            context => new FiksArkivSettingsMigration.FiksArkivSettingsMigrator(projectFolder).Migrate(context.Edits)
        );
        yield return Migration.Define(
            "app.allowedContributors",
            async context =>
                AllowedContributorsMigration.Plan(await context.Files.ReadMetadata(context.CancellationToken))
        );
        yield return Migration.Define(
            "app.generatedFileContentTypes",
            context => GeneratedFileContentTypesMigration.Plan(context.Files, context.CancellationToken)
        );
        var schemas = Migration.Define(
            "app.schemaRefs",
            context => SchemaRefMigration.Plan(projectFolder, appPackageVersion, context.CancellationToken)
        ) with
        {
            AnalyzeIfBlocked = (_, _) =>
                Task.FromResult<IReadOnlyList<UpgradeFinding>>([SchemaRefMigration.NoTargetVersion()]),
        };
        yield return schemas.Requires(restore);
    }
}
