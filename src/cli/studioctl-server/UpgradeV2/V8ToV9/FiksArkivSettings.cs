using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Removes the settings of Fiks Arkiv that v9 does not have. A Fiks Arkiv task in v9 always moves the process on when
/// it concludes: with the success action once the archive confirms the record, and with the error action
/// (<c>reject</c> unless set) when the archiving cannot succeed. It never confirms the instance, which the app does
/// when the process ends if application metadata says so. An app that had a transition off gets a behavior it did
/// not have, so the finding says what to look at.
/// </summary>
/// <remarks>
/// v9 refuses to start when a Fiks Arkiv task is not followed by an exclusive gateway with two ways out, one for a
/// confirmed archiving and one for a rejected. Where a rejected case should go is for the app team to decide, so the
/// process is left as it is.
/// </remarks>
internal sealed class FiksArkivSettings : IMigration
{
    private const string FiksArkiv = "fiksArkiv";
    private const string Reject = "[\"equals\", [\"gatewayAction\"], \"reject\"]";

    private static readonly SectionSetting<bool>[] _settings =
    [
        V8Settings.FiksArkivMoveOnSuccess,
        V8Settings.FiksArkivMoveOnError,
        V8Settings.FiksArkivMarkInstanceComplete,
    ];

    public string Id => "app.fiksArkivSettings";
    public string Name => "Fiks Arkiv settings";
    public string CleanMessage => "No Fiks Arkiv settings to migrate";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.ReadsSource(V8Code.Files);
        var settings = migration.Edits(FormsAppFiles.AppSettings);
        var process = migration.Reads(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            var section = FiksArkivSection.Of(run.Read(code));
            if (section.Name is { } name)
            {
                foreach (var file in run.Open(settings))
                    Remove(run, file, name);
            }
            else
            {
                run.Report(
                    Finding.Manual(
                        "fiksArkiv.unknownSection",
                        "The code names the section of the Fiks Arkiv settings with something the upgrade cannot read. "
                            + $"Remove {string.Join(", ", _settings.Select(setting => setting.Key))} from that section in the settings files: v9 does not have them. "
                            + "A Fiks Arkiv task in v9 always moves the process on when it concludes, and never confirms the instance.",
                        section.NamedAt is { } at ? [at] : []
                    )
                );
            }

            if (run.Read(process) is { } processFile)
                CheckGateways(run, processFile);
        });
    }

    private static void Remove(MigrationRun run, OpenFile<AppSettingsDocument> file, string section)
    {
        var parser = new AppSettingsParser(file.Document);
        var writer = new AppSettingsWriter(file.Document, file.Edit);
        foreach (var inSection in _settings)
        {
            var setting = inSection.In(section);
            // A value that is not true or false is one v8 could not bind, and an app with it did not start.
            var parsed = parser.TryParse(setting, out var value, out var problem);
            if (!writer.Remove(setting))
                continue;

            var where = new Evidence(file.Path, (value?.Range ?? problem?.Range)?.Start.Line ?? 0, setting.Key);
            bool? was = parsed ? value?.Value : false;
            run.Report(Removed(inSection, was, where));
        }
    }

    // What changes for an app with the setting as it was: on, off, or not given, which giving it null is too.
    private static Finding Removed(SectionSetting<bool> setting, bool? was, Evidence where)
    {
        var (key, path) = (where.Symbol, where.Path);
        if (setting == V8Settings.FiksArkivMarkInstanceComplete)
        {
            return Finding.Changed(
                "fiksArkiv.removedConfirmation",
                was == true
                    ? $"Removed {key} (true) from {path}. The v9 Fiks Arkiv task never confirms the instance. The app confirms it when the process ends with onProcessEnd.confirm in applicationmetadata.json, which the 'Confirmation at process end' step sets for an app with a Fiks Arkiv task."
                    : $"Removed {key} from {path}. The setting does not exist in v9, and the v9 Fiks Arkiv task never confirms the instance, so the behavior is unchanged.",
                [where]
            );
        }

        // v8 moved on unless told otherwise.
        if (was ?? true)
        {
            return Finding.Changed(
                "fiksArkiv.removedAutomaticTransition",
                $"Removed {key} from {path}. A Fiks Arkiv task in v9 always moves the process on when it concludes, so the setting does not exist and the behavior is unchanged.",
                [where]
            );
        }

        return setting == V8Settings.FiksArkivMoveOnSuccess
            ? Finding.Manual(
                "fiksArkiv.reviewSuccessTransition",
                $"Removed {key} (false) from {path}, and the behavior changes: in v8 the instance stayed on the Fiks Arkiv task after the archive confirmed the record, to be moved on by hand. In v9 the task always moves the process on with successHandling.action once the receipt arrives. Review what the instance was waiting for while it stayed put, and model it as a task after the Fiks Arkiv task if it is still needed.",
                [where]
            )
            : Finding.Manual(
                "fiksArkiv.reviewErrorTransition",
                $"Removed {key} (false) from {path}, and the behavior changes: in v8 a rejected archiving failed the task and left the instance for manual follow-up. In v9 the task always moves the process on with errorHandling.action ('reject' by default), so the process has to route that action: make sure an exclusive gateway follows the Fiks Arkiv task with a flow for {Reject} to where someone follows the case up, and that the service owner has the 'reject' right in policy.xml.",
                [where]
            );
    }

    private static void CheckGateways(MigrationRun run, ReadFile<FormsProcessDocument> file)
    {
        var v8 = new V8ProcessParser(file.Document);
        var v9 = new V9ProcessParser(file.Document);
        var gateways = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in file.Document.ExclusiveGateways)
        {
            if (v9.TryParse(entry, out var gateway, out _))
                gateways.Add(gateway.Id);
        }

        var flows = new List<V9SequenceFlow>();
        foreach (var entry in file.Document.SequenceFlows)
        {
            if (v9.TryParse(entry, out var flow, out _))
                flows.Add(flow);
        }

        var outgoing = flows.ToLookup(flow => flow.Source, flow => flow.Target, StringComparer.Ordinal);
        foreach (var entry in file.Document.Tasks)
        {
            if (
                !v8.TryParse(entry, out var task, out _)
                || task.Element != ProcessTaskElement.ServiceTask
                || !task.IsTaskType(FiksArkiv)
            )
                continue;

            var taskAt = new Evidence(file.Path, entry.Range.Start.Line, task.Id);
            var targets = outgoing[task.Id].ToList();
            if (targets.Count == 0 || !targets.TrueForAll(gateways.Contains))
            {
                run.Report(
                    Finding.Manual(
                        "fiksArkiv.addGateway",
                        $"The Fiks Arkiv task '{task.Id}' is not followed by an exclusive gateway. In v9 the task always moves the process on when it concludes, with the success action once the archive confirms the record and with 'reject' when the archiving cannot succeed, and the app refuses to start until a gateway right after the task separates the two. Add an exclusive gateway with a default flow for the confirmed case and a flow with {Reject} to where someone follows a rejected case up.",
                        [taskAt, .. targets.Select(target => new Evidence(file.Path, Symbol: target))]
                    )
                );
                continue;
            }

            foreach (var gateway in targets)
            {
                var exits = outgoing[gateway].ToList();
                if (exits.Count >= 2)
                    continue;
                run.Report(
                    Finding.Manual(
                        "fiksArkiv.addGatewayExit",
                        $"The exclusive gateway '{gateway}' after the Fiks Arkiv task '{task.Id}' has fewer than two outgoing flows, and the v9 app refuses to start until it has at least two: a default flow for the confirmed case and a flow with {Reject} to where someone follows a rejected case up.",
                        [
                            taskAt,
                            new Evidence(file.Path, Symbol: gateway),
                            .. exits.Select(exit => new Evidence(file.Path, Symbol: exit)),
                        ]
                    )
                );
            }
        }
    }
}
