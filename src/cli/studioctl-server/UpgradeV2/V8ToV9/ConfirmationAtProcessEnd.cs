using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Has a v9 app confirm its instances as complete when the process ends, where a task of the v8 app confirmed them:
/// the eFormidling task once the shipment was delivered, and the Fiks Arkiv task once the archive confirmed the record
/// when <c>SuccessHandling:MarkInstanceComplete</c> was on. The v9 tasks never confirm. Only
/// <c>onProcessEnd.confirm</c> in application metadata does, once the process has ended.
/// </summary>
/// <remarks>
/// The settings are read as they were before the upgrade, since the Fiks Arkiv settings migration removes the one
/// that says it.
/// </remarks>
internal sealed class ConfirmationAtProcessEnd : IMigration
{
    private const string EFormidling = "eFormidling";
    private const string FiksArkiv = "fiksArkiv";
    private const string Confirm = "\"onProcessEnd\": { \"confirm\": true }";

    public string Id => "app.onProcessEndConfirm";
    public string Name => "Confirmation at process end";
    public string CleanMessage => "No eFormidling or Fiks Arkiv task confirmed instances in v8";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Reads(FormsAppFiles.Process);
        var code = migration.ReadsSource(FormsAppFiles.Code);
        var settings = migration.ReadsSource(FormsAppFiles.AppSettings);
        var metadata = migration.Edits(FormsAppFiles.Metadata);
        migration.Runs(run =>
        {
            if (run.Read(process) is not { } processFile)
                return;

            // v8 finds the task it carries out by its type, ignoring case.
            var v8 = new V8ProcessParser(processFile.Document);
            var eFormidling = new List<(V8ProcessTask Task, Evidence Where)>();
            var fiksArkiv = new List<Evidence>();
            foreach (var entry in processFile.Document.Tasks)
            {
                if (!v8.TryParse(entry, out var task, out _))
                    continue;
                var where = new Evidence(processFile.Path, entry.Range.Start.Line, task.Id);
                if (string.Equals(task.TaskType, EFormidling, StringComparison.OrdinalIgnoreCase))
                    eFormidling.Add((task, where));
                else if (string.Equals(task.TaskType, FiksArkiv, StringComparison.OrdinalIgnoreCase))
                    fiksArkiv.Add(where);
            }

            var reasons = new List<string>();
            var evidence = new List<Evidence>();
            foreach (var (task, where) in eFormidling.Where(sending => !sending.Task.DisabledEverywhere))
            {
                reasons.Add(
                    $"the eFormidling task '{task.Id}' confirmed the instance as complete once the shipment was delivered"
                );
                evidence.Add(where);
            }

            if (fiksArkiv.Count > 0)
            {
                var section = FiksArkivSection.Of(run.Read(code));
                if (section.Name is null)
                {
                    run.Report(
                        Finding.Manual(
                            "process.unknownConfirmation",
                            $"The code names the section of the Fiks Arkiv settings with something the upgrade cannot read, so it does not know whether the Fiks Arkiv task confirmed instances as complete in v8. If SuccessHandling:MarkInstanceComplete is on in that section, set {Confirm} in {AppPaths.Metadata}: the v9 task does not confirm.",
                            [.. NamedAt(section), .. fiksArkiv]
                        )
                    );
                }
                else if (MarkInstanceComplete(run, run.Read(settings), section.Name) is { } on)
                {
                    foreach (var where in fiksArkiv)
                    {
                        reasons.Add(
                            $"the Fiks Arkiv task '{where.Symbol}' confirmed the instance as complete once the archive confirmed the record, with MarkInstanceComplete on in {string.Join(", ", on.Select(setting => setting.Path))}"
                        );
                    }
                    evidence.AddRange([.. fiksArkiv, .. on]);
                }
            }

            if (reasons.Count == 0)
            {
                if (eFormidling.Count > 0)
                    run.Report(Disabled(eFormidling.Select(task => task.Where)));
                return;
            }

            var reason = "in v8 " + string.Join("; and ", reasons);
            if (run.Open(metadata) is not { } file)
            {
                run.Report(
                    Finding.Manual(
                        "process.missingConfirmationMetadata",
                        $"Could not find {AppPaths.Metadata}. Add {Confirm} to it: {reason}.",
                        [.. evidence]
                    )
                );
                return;
            }

            if (!new V9ApplicationMetadataParser(file.Document).TryParseApplication(out var application, out _))
                return;

            var confirmAt = new Evidence(file.Path, Symbol: "onProcessEnd.confirm");
            switch (application.ConfirmOnProcessEnd)
            {
                case true:
                    run.Report(
                        Finding.Checked(
                            "process.alreadyConfirms",
                            $"{file.Path} already sets onProcessEnd.confirm, so the app keeps confirming instances: {reason}.",
                            [confirmAt, .. evidence]
                        )
                    );
                    break;
                // Only someone who has already upgraded the app writes onProcessEnd, so this is their choice.
                case false:
                    run.Report(
                        Finding.Warning(
                            "process.keptConfirmation",
                            $"{file.Path} sets onProcessEnd.confirm to false, so the v9 app does not confirm instances as complete, while {reason}. Left it as it is. Set it to true if the service owner relies on the confirmation.",
                            [confirmAt, .. evidence]
                        )
                    );
                    break;
                default:
                    new V9ApplicationMetadataWriter(file.Edit).SetConfirmOnProcessEnd(true);
                    run.Report(
                        Finding.Changed(
                            "process.enabledConfirmation",
                            $"Set onProcessEnd.confirm in {file.Path}: {reason}. The v9 tasks do not confirm, so the app confirms the instance as complete when the process ends instead.",
                            [confirmAt, .. evidence]
                        )
                    );
                    break;
            }
        });
    }

    // Where the setting is on, when it is on somewhere. A warning says where it is off, since v8 confirmed only in the
    // environments where it was on, and onProcessEnd.confirm applies in every environment.
    private static List<Evidence>? MarkInstanceComplete(
        MigrationRun run,
        ValueList<ReadFile<AppSettingsDocument>> files,
        string section
    )
    {
        var setting = V8Settings.FiksArkivMarkInstanceComplete.In(section);
        var baseFile = AppPath.Parse(AppPaths.App + "/" + AppPaths.AppSettingsFileName);
        var on = new List<Evidence>();
        var off = new List<(Evidence Where, string Shown)>();
        foreach (var file in files)
        {
            if (!new AppSettingsParser(file.Document).TryParse(setting, out var value, out _) || value is null)
                continue;

            var where = new Evidence(file.Path, value.Range.Start.Line, setting.Key);
            if (value.Value)
                on.Add(where);
            else
                off.Add((where, file.Path.Value));
        }

        // Where the base file leaves it unset, v8 took it off in every environment whose own file does not set it.
        if (!on.Concat(off.Select(file => file.Where)).Any(where => where.Path == baseFile))
            off.Insert(0, (new Evidence(baseFile, Symbol: setting.Key), $"{baseFile} (not set, off by default)"));
        if (on.Count == 0)
            return null;
        if (off.Count > 0)
        {
            run.Report(
                Finding.Warning(
                    "process.confirmationOverrides",
                    $"MarkInstanceComplete was off in {string.Join(", ", off.Select(file => file.Shown))}, so the Fiks Arkiv task did not confirm instances in those environments. onProcessEnd.confirm applies in every environment.",
                    [.. off.Select(file => file.Where)]
                )
            );
        }

        return on;
    }

    private static IEnumerable<Evidence> NamedAt(FiksArkivSection section) => section.NamedAt is { } at ? [at] : [];

    private static Finding Disabled(IEnumerable<Evidence> tasks) =>
        Finding.Warning(
            "process.deliveryDisabled",
            $"The eFormidling task(s) {string.Join(", ", tasks.Select(task => $"'{task.Symbol}'"))} are disabled in every environment, so in v8 they sent nothing and confirmed nothing, and onProcessEnd.confirm was not set. When you enable one, also set {Confirm} in {AppPaths.Metadata} to confirm instances as complete, as v8 did once a shipment was delivered.",
            [.. tasks]
        );
}
