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
        yield return Migration.Define("app.serviceTaskElements", _ => ServiceTaskElementMigration.Plan(projectFolder));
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
            _ => RequiredIndicatorTextMigration.Plan(projectFolder)
        );
        yield return Migration.Define("app.calculationLists", _ => CalculationListMigration.Plan(projectFolder));
    }

    public IEnumerable<Migration> AfterLayouts(RestoredApi? api, Migration? restore)
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.subformPdfConfig",
            context => SubformPdfConfigMigration.Plan(projectFolder, context.CancellationToken)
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
        yield return Migration.Define("app.serviceTaskPages", context => ServiceTaskPageMigration.Plan(context.Files));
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
                new PdfServiceTaskMigration.PdfServiceTaskMigrator(context.Files, scanner.PristineView).Plan(
                    context.CancellationToken
                )
        ) with
        {
            AnalyzeIfBlocked = PdfServiceTaskMigration.PdfServiceTaskMigrator.InspectSource,
        };
        yield return Migration.Define(
            "app.serviceOwnerPolicy",
            _ => new PolicyMigration.ServiceOwnerPolicyMigrator(projectFolder).Plan()
        );
        yield return Migration.Define(
            "app.eFormidlingServiceTasks",
            context => new EFormidlingServiceTaskMigration.EFormidlingServiceTaskMigrator(context.Files).Plan()
        );
        yield return Migration.Define(
            "app.insertedServiceTaskPolicy",
            _ => new PolicyMigration.InsertedServiceTaskPolicyMigrator(projectFolder).Plan()
        );
        yield return Migration.CheckSource(
            "app.feedbackTasksBehindServiceTasks",
            _ => new ProcessAdvisories.FeedbackAfterServiceTaskAdvisor(projectFolder).Analyze()
        );
        yield return Migration.Define("app.onProcessEndConfirm", _ => OnProcessEndConfirmMigration.Plan(projectFolder));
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
            _ => new FiksArkivSettingsMigration.FiksArkivSettingsMigrator(projectFolder).Plan()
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
            context => SchemaRefMigration.Plan(projectFolder, api, context.CancellationToken)
        ) with
        {
            AnalyzeIfBlocked = (_, _) =>
                Task.FromResult<IReadOnlyList<UpgradeFinding>>([SchemaRefMigration.NoTargetVersion()]),
        };
        yield return schemas.Requires(restore);
    }
}
