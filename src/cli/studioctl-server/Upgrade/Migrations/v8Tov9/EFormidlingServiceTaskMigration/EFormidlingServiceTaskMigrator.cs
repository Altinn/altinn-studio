using System.Xml;
using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.EFormidlingServiceTaskMigration;

/// <summary>
/// Coordinates the migration away from the deprecated <c>eFormidling</c> block in
/// applicationmetadata.json: adds an <c>eFormidling</c> service task to the process after the task
/// the legacy <c>sendAfterTaskId</c> pointed at, expresses the legacy
/// <c>AppSettings:EnableEFormidling</c> gate as <c>&lt;altinn:disabled&gt;</c> configuration, then
/// strips the legacy block and setting. See <see cref="ApplicationMetadataEFormidlingRewriter"/> for
/// the legacy semantics.
/// </summary>
internal sealed class EFormidlingServiceTaskMigrator(UpgradeApp files)
{
    /// <summary>
    /// Runs the migration. The result carries any warnings, plus a to-do when manual follow-up is
    /// required (e.g. a task that could not be migrated left the legacy block in place). No warnings and
    /// no to-dos means a clean migration (or nothing to migrate). Throws if a required file is
    /// malformed in a way we cannot recover from.
    /// </summary>
    public async Task<MigrationResult> Plan()
    {
        var findings = new List<UpgradeFinding>();
        var edits = new List<WorkspaceEdit>();
        var metadataFile = UpgradeApp.Find(files.Root, AppPaths.Metadata);
        if (metadataFile is null)
        {
            // Nothing to migrate and no block left behind, so no manual follow-up is implied.
            findings.Add(
                UpgradeFinding.Warning(
                    "eformidling.missingMetadata",
                    "Could not find config/applicationmetadata.json; skipped eFormidling migration.",
                    [MetadataEvidence()]
                )
            );
            return new MigrationResult(findings: findings);
        }

        var metadataRewriter = new ApplicationMetadataEFormidlingRewriter(metadataFile, findings);
        var config = metadataRewriter.ReadLegacyConfiguration();
        if (metadataRewriter.HasDuplicateBlocks)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "metadata.duplicateEFormidling",
                        $"Keep one eFormidling configuration in {AppPaths.ProjectRelative(AppPaths.Metadata)} and rerun the upgrade.",
                        [MetadataEvidence()]
                    ),
                ]
            );
        }
        var appFolder = Path.Combine(files.Root, AppPaths.App);
        if (config is null || config.IsEmpty)
        {
            // An empty block never configured a shipment. A previous migration may also have
            // removed the block but left an inline gate which still needs manual cleanup.
            if (config is not null && metadataRewriter.PlanBlockRemoval() is { } empty)
            {
                edits.Add(empty);
                findings.Add(
                    UpgradeFinding.Warning(
                        "eformidling.emptyBlock",
                        "Removed an empty legacy eFormidling block from applicationmetadata.json; no eFormidling "
                            + "service task was added.",
                        [MetadataEvidence()]
                    )
                );
            }
            var remaining = await AppSettingsEFormidlingRewriter.Read(appFolder, cleanupOnly: true);
            edits.AddRange(remaining.PlanGateCleanup(retire: false));
            findings.AddRange(remaining.Findings);
            // A rerun finds the task the first run installed. Nothing at build time catches a missing registration.
            if (HasEnabledTask() && !AppRegistersEFormidlingServices(appFolder))
                findings.Add(MissingRegistration());
            return Finish(findings, edits);
        }

        if (string.IsNullOrWhiteSpace(config.SendAfterTaskId))
        {
            // Without a sendAfterTaskId the legacy backend never sent a shipment, but the block
            // still holds configuration the developer may want to keep. Leave everything in place
            // (the analyzer error keeps pointing at it) so nothing is lost silently.
            findings.Add(
                UpgradeFinding.Manual(
                    "eformidling.missingSourceTaskId",
                    "The legacy eFormidling configuration has no sendAfterTaskId, so there is no task to attach "
                        + "the eFormidling service task to (the legacy backend never sent a shipment for this "
                        + "configuration). Left applicationmetadata.json unchanged - add an 'eFormidling' service "
                        + "task manually or remove the eFormidling block.",
                    [MetadataEvidence("sendAfterTaskId")]
                )
            );
            return new MigrationResult(findings: findings);
        }

        var processFile = UpgradeApp.Find(files.Root, AppPaths.Process);
        if (processFile is null)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "eformidling.missingProcess",
                    "applicationmetadata.json configures legacy eFormidling, but config/process/process.bpmn "
                        + "was not found; cannot add the eFormidling service task. Left applicationmetadata.json "
                        + "unchanged.",
                    [MetadataEvidence("sendAfterTaskId"), new(AppPaths.Process)]
                )
            );
            return new MigrationResult(findings: findings);
        }

        var settingsRewriter = await AppSettingsEFormidlingRewriter.Read(appFolder);
        var gate = settingsRewriter.ReadGate();

        var processRewriter = new EFormidlingProcessRewriter(processFile, findings);
        var result = processRewriter.InsertEFormidlingServiceTask(
            config.SendAfterTaskId,
            new TaskUiSettings(files).FindDataTypeForTask(config.SendAfterTaskId, findings),
            config,
            gate
        );

        if (result is EFormidlingInsertResult.Blocked blocked)
        {
            // Retain both settings until a task can take over shipment delivery.
            findings.Add(blocked.Cause);
            findings.Add(
                UpgradeFinding.Manual(
                    "eformidling.insertTask",
                    "Left the eFormidling block in applicationmetadata.json unchanged because the eFormidling "
                        + "service task could not be inserted automatically. Add the service task manually (or fix "
                        + "the process) and re-run the upgrade to strip the block.",
                    [MetadataEvidence(), .. blocked.Cause.Evidence]
                )
            );
            return new MigrationResult(findings: findings);
        }

        if (result is EFormidlingInsertResult.Installed { Created: true } installed)
        {
            edits.Add(await processRewriter.PlanEdit());
            if (!gate.EnabledEverywhere)
            {
                var (code, message) = gate.EnabledAnywhere
                    ? (
                        "eformidling.disabledEnvironments",
                        "AppSettings:EnableEFormidling differed per environment. The migrated service task mirrors "
                            + $"that with <altinn:disabled env=\"...\"> element(s) for "
                            + $"[{string.Join(", ", gate.DisabledEnvironments())}] - review them in process.bpmn."
                    )
                    : (
                        "eformidling.disabled",
                        "AppSettings:EnableEFormidling was not enabled in any appsettings file, so the legacy "
                            + "configuration never sent a shipment. The migrated service task carries the "
                            + "configuration but is <altinn:disabled> - remove the disabled element in process.bpmn "
                            + "to activate it."
                    );
                findings.Add(UpgradeFinding.Warning(code, message, [new(AppPaths.Process, 0, installed.TaskId)]));
            }
        }

        // A retry compares the installed task to the legacy configuration, including the gate.
        // Retiring the gate alone would make a matching, enabled task look like a conflict.
        var removal = metadataRewriter.PlanBlockRemoval();
        if (removal is not null)
            edits.Add(removal);
        edits.AddRange(settingsRewriter.PlanGateCleanup(retire: removal is not null));
        findings.AddRange(settingsRewriter.Findings);

        if (config.ServiceId is not null)
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "eformidling.droppedServiceId",
                    $"The legacy eFormidling serviceId ('{config.ServiceId}') has no equivalent in the v9 service "
                        + "task configuration and was dropped - the eFormidling integration point resolves the "
                        + "service from the receiver's capabilities.",
                    [MetadataEvidence("serviceId")]
                )
            );
        }

        if (gate.EnabledAnywhere && !AppRegistersEFormidlingServices(appFolder))
            findings.Add(MissingRegistration());

        return Finish(findings, edits);
    }

    private static UpgradeEvidence MetadataEvidence(string? property = null) =>
        new(AppPaths.Metadata, 0, property is null ? "eFormidling" : $"eFormidling.{property}");

    private static UpgradeFinding MissingRegistration() =>
        UpgradeFinding.Manual(
            "eformidling.missingRegistration",
            "Could not find an eFormidling registration in the app's C# code. Without it, v9 stops at "
                + "startup where eFormidling is enabled - make sure Program.cs registers the services "
                + "with AddEFormidling().WithMetadata<T>() (and that T implements IEFormidlingMetadata).",
            [new(AppPaths.App, 0, "AddEFormidling")]
        );

    /// <summary>
    /// Whether process.bpmn has an eFormidling task that is not disabled in every environment. A process that
    /// cannot be read has none here; other steps report it.
    /// </summary>
    private bool HasEnabledTask()
    {
        if (files.Read(AppPaths.Process) is not { } processFile || !processFile.TryDecodeUtf8(out var decoded))
            return false;

        try
        {
            return OnProcessEndConfirmMigration
                .TasksOfType(XDocument.Parse(decoded.Text), "eFormidling")
                .Exists(task => !OnProcessEndConfirmMigration.IsDisabledEverywhere(task.Task));
        }
        catch (XmlException)
        {
            return false;
        }
    }

    // One follow-up covers every setting the editors could not remove safely.
    private static MigrationResult Finish(List<UpgradeFinding> findings, List<WorkspaceEdit> edits)
    {
        var retained = findings
            .Where(item =>
                item.Code
                    is "eformidling.retainedMetadataBlock"
                        or "eformidling.invalidMetadataRewrite"
                        or "eformidling.retainedGate"
            )
            .SelectMany(item => item.Evidence)
            .ToArray();
        if (retained.Length > 0)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "eformidling.finishCleanup",
                    "eFormidling service task migration needs manual follow-up. Review the warnings above.",
                    retained
                )
            );
        }
        return new MigrationResult(findings, edits);
    }

    /// <summary>
    /// Best-effort check that the app registers the eFormidling services somewhere in its C# code.
    /// The legacy backend only logged an error when they were missing; v9 stops at startup.
    /// </summary>
    private static bool AppRegistersEFormidlingServices(string appFolder)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(appFolder, "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(appFolder, file);
                if (
                    relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                )
                {
                    continue;
                }

                // Deliberately the shared prefix of the v8 and v9 method names, so this reads the same
                // whether or not the registration rewrite has already run over the file.
                if (File.ReadAllText(file).Contains("AddEFormidling", StringComparison.Ordinal))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The scan runs after the migration has already been applied; if reading the app's files
            // fails we simply skip this advisory warning rather than fail an otherwise-completed run.
            return true;
        }

        return false;
    }
}
