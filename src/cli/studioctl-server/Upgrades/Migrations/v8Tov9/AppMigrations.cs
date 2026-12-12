using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.CSharpApiMigration;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.IndexMigration;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

/// <summary>Rules ordered by the app documents they consume.</summary>
internal sealed class AppMigrations(string projectFolder, string projectFile, CSharpMigrations source)
{
    /// <summary>These checks do not require a selected target framework or restored packages.</summary>
    public IEnumerable<Migration> SourceChecks()
    {
        yield return Migration.Define(
            "app.appFileNameCase",
            "App file name casing",
            "App file and folder names match the names v9 reads",
            _ =>
            {
                var appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;
                return new AppFileNameCaseDetector(appFolder).Detect();
            }
        );
        yield return Migration.Define(
            "app.customTaskTypes",
            "Custom task types",
            "No custom task types in the process",
            async _ => await ProcessAdvisories.CustomTaskTypeAdvisor.Analyze(projectFolder)
        );
    }

    public IEnumerable<Migration> BeforeLayouts()
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.serviceTaskElements",
            "Service task elements",
            "No built-in service task type on a bpmn:task element",
            async context => await ServiceTaskElementMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.maskinportenSettingsSection",
            "Maskinporten settings and scopes",
            "No obsolete MaskinportenSettings configuration and no Maskinporten scopes found",
            _ => Maskinporten(scanner, projectFolder)
        );
        yield return Migration.Define(
            "app.settings",
            "App settings",
            "No obsolete configuration settings",
            async context =>
            {
                var plan = await AppSettingsMigration.Plan(
                    Path.GetDirectoryName(projectFile) ?? projectFile,
                    context.CancellationToken
                );
                return new MigrationResult(
                    [.. plan.Steps.SelectMany(step => step.Result.Messages)],
                    edits: plan.Edits,
                    findings: [.. plan.Steps.SelectMany(step => step.Result.Findings)]
                );
            }
        );
        yield return Migration.Define(
            "app.launchSettings",
            "Launch settings",
            "No changes",
            async context =>
            {
                var log = new MigrationLog();
                if (await LaunchSettingsMigration.Migrate(projectFile, context.Edits, log))
                {
                    log.Ok("Launch settings migrated");
                }
                else
                {
                    log.Skip("Launch settings already up to date");
                }

                return log.Result;
            }
        );
        yield return Migration.Define(
            "app.textResourceKeys",
            "Renamed text keys",
            "No changes",
            async context =>
            {
                var log = new MigrationLog();
                await TextResourceKeyMigration.Migrate(projectFolder, context.Edits, log);
                return log.Result;
            }
        );
        yield return Migration.Define(
            "app.validationDescriptionTextKeys",
            "Validation issue text keys",
            "No validation issue sets Description to a text key or next to CustomTextKey",
            async _ => await source.ValidationTextKeys(projectFolder)
        );
    }

    private static MigrationResult Maskinporten(CSharpSourceScanner scanner, string projectFolder)
    {
        var boundSections = new MaskinportenClientOverrideDetector(scanner).NamedSections();
        var detector = new MaskinportenSettingsSectionDetector(projectFolder, boundSections);
        var sections = detector.Detect();

        // The inventory reads the scopes out of the very sections the step above tells the developer to
        // delete, so it runs after the detector and takes what it found.
        var inventory = new MaskinportenScopeInventory(scanner, projectFolder, detector.ConfiguredScopes()).Describe();

        return new MigrationResult([.. sections.Messages, .. inventory.Messages]);
    }

    internal static IEnumerable<Migration> LayoutSettings(string projectFolder)
    {
        yield return Migration.Define(
            "app.requiredIndicatorTexts",
            "Required field marker texts",
            "No changes",
            async context =>
            {
                var log = new MigrationLog();
                var result = await RequiredIndicatorTextMigration.Migrate(projectFolder, context.Edits);
                foreach (var warning in result.Warnings)
                {
                    log.Warning(warning);
                }

                if (result.Warnings.Count == 0)
                {
                    log.Skip("No overrides of form_filler.required_label found");
                }

                return log.Result;
            }
        );
        yield return Migration.Define(
            "app.calculationLists",
            "Calculations",
            "No calculations keyed by field",
            async context => await CalculationListMigration.Migrate(projectFolder, context.Edits)
        );
    }

    public IEnumerable<Migration> AfterLayouts(bool usePackageVersion)
    {
        var scanner = source.Scanner;
        yield return Migration.Define(
            "app.subformPdfConfig",
            "Subform PDF tasks",
            "No subform PDF tasks to migrate",
            async context => await SubformPdfConfigMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.invalidValidationMasks",
            "Invalid input validation lists",
            "No changes",
            async context =>
            {
                var log = new MigrationLog();
                await InvalidValidationMaskMigration.MigrateSettings(projectFolder, context.Edits, log);
                return log.Result;
            }
        );
        yield return Migration.Define(
            "app.indexCshtml",
            "Index.cshtml",
            "No changes",
            async context => await new IndexCshtmlMigrator(projectFolder).Plan(context.CancellationToken)
        );
        yield return Migration.Define(
            "app.serviceTaskPages",
            "Service task pages",
            "No service task lists a page",
            async context => await ServiceTaskPageMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.navigationValidation",
            "Navigation validation",
            "No navigation validation changes need review",
            async _ => await new NavigationValidationAdvisor(projectFolder).Analyze()
        );
        yield return Migration.Define(
            "app.dataTypeTaskIds",
            "Data type taskIds",
            "No data type has a taskId",
            async context => DataTypeTaskIdsMigration.Plan(await context.Files.ReadMetadata(context.CancellationToken))
        ) with
        {
            AnalyzeIfBlocked = async (files, token) =>
                DataTypeTaskIdsMigration.Plan(await files.ReadMetadata(token), canEdit: false).Findings,
        };
        yield return Migration.Define(
            "app.pdfServiceTasks",
            "PDF service tasks",
            "No enablePdfCreation flags remain",
            async context =>
                await new PdfServiceTaskMigration.PdfServiceTaskMigrator(context.Files, scanner.PristineView).Migrate(
                    context.Edits,
                    context.CancellationToken
                ),
            UpgradeMessageStatus.Ok
        );
        yield return Migration.Define(
            "app.serviceOwnerPolicy",
            "Service-owner policy",
            "policy.xml already grants the service owner the required process-transition rights",
            async context => await new PolicyMigration.ServiceOwnerPolicyMigrator(projectFolder).Migrate(context.Edits),
            UpgradeMessageStatus.Ok
        );
        yield return Migration.Define(
            "app.eFormidlingServiceTasks",
            "eFormidling service tasks",
            "No legacy eFormidling configuration remains",
            async context =>
                await new EFormidlingServiceTaskMigration.EFormidlingServiceTaskMigrator(projectFolder).Migrate(
                    context.Edits
                ),
            UpgradeMessageStatus.Ok
        );
        yield return Migration.Define(
            "app.insertedServiceTaskPolicy",
            "User access to inserted service tasks",
            "No user rule needs extending to the inserted service tasks",
            async context =>
                await new PolicyMigration.InsertedServiceTaskPolicyMigrator(projectFolder).Migrate(context.Edits),
            UpgradeMessageStatus.Ok
        );
        yield return Migration.Define(
            "app.feedbackTasksBehindServiceTasks",
            "Feedback tasks",
            "No feedback tasks found",
            _ => new ProcessAdvisories.FeedbackAfterServiceTaskAdvisor(projectFolder).Analyze()
        );
        yield return Migration.Define(
            "app.onProcessEndConfirm",
            "Confirmation at process end",
            "No eFormidling or Fiks Arkiv task confirmed instances in v8",
            async context => await OnProcessEndConfirmMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.removeHiddenDataSetting",
            "Hidden data removal",
            "No hidden fields hold data, or RemoveHiddenData is already set",
            async context =>
            {
                var appFolder = Path.GetDirectoryName(projectFile) ?? projectFile;
                return await RemoveHiddenDataSettingMigration.Migrate(projectFolder, appFolder, context.Edits);
            }
        );
        yield return Migration.Define(
            "app.fiksArkivSettings",
            "Fiks Arkiv settings",
            "No Fiks Arkiv settings to migrate",
            async context =>
                await new FiksArkivSettingsMigration.FiksArkivSettingsMigrator(projectFolder).Migrate(context.Edits)
        );
        yield return Migration.Define(
            "app.allowedContributors",
            "allowedContributors spelling",
            "No allowedContributers to rename",
            async context => await AllowedContributorsMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.generatedFileContentTypes",
            "Content types for generated files",
            "The data types for generated files accept their content types",
            async context => await GeneratedFileContentTypesMigration.Migrate(projectFolder, context.Edits)
        );
        yield return Migration.Define(
            "app.schemaRefs",
            "Schema references",
            "No changes",
            async context =>
            {
                var log = new MigrationLog();
                // Restore can raise the selected version while repairing a downgrade.
                var appPackageVersion = usePackageVersion
                    ? new ProjectChecks.ProjectChecks(projectFile).AppPackageVersion()
                    : null;
                if (appPackageVersion is null)
                {
                    log.Warning(
                        "Kept schema references: no Altinn.App package version was set in this run. Point any $schema still "
                            + "on altinncdn.no at https://altinn.studio/designer/app-dist/<version>/schemas/json/... manually."
                    );
                    return log.Result;
                }

                var result = await SchemaRefMigration.Migrate(projectFolder, appPackageVersion, context.Edits);
                if (result.ReferencesUpdated > 0)
                {
                    log.Ok(
                        $"Updated {result.ReferencesUpdated} schema reference(s) to {SchemaRefMigration.AppDistUrl(appPackageVersion)}"
                    );
                }
                else if (result.Warnings.Count == 0)
                {
                    log.Skip("No altinncdn.no schema references to update");
                }

                foreach (var warning in result.Warnings)
                    log.Warning(warning);

                return log.Result;
            }
        );
    }
}
