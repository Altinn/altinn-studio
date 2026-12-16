using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V7ToV8;

internal sealed class ProcessExtensions : IMigration
{
    public string Id => "app.process";
    public string Name => "Process task types and actions";

    public void Define(MigrationBuilder migration)
    {
        var process = migration.Edits(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Open(process) is not { } file)
            {
                run.Report(
                    Finding.Failed("checkout.missingProcess", $"The app has no process file at {AppPaths.Process}.")
                );
                return;
            }

            var read = new V7ProcessParser(file.Document);
            var v7 = new V7ProcessWriter(file.Edit);
            var v8 = new V8ProcessWriter(file.Edit);
            if (v8.SetAltinnNamespace())
                run.Report(
                    Finding.Changed(
                        "process.namespace",
                        $"Set the Altinn namespace in {file.Path} to {FormsProcess.AltinnNamespace}.",
                        [new Evidence(file.Path)]
                    )
                );

            // A flow can precede its source task, and several flows can give the same task a reject action.
            var reject = new HashSet<ProcessTaskEntry>();
            var defaults = new HashSet<ExclusiveGatewayEntry>();
            foreach (var flow in file.Document.SequenceFlows)
            {
                if (!read.TryParse(flow, out var value, out var problem))
                {
                    run.Report(
                        Finding.Failed(
                            "process.invalidFlow",
                            $"Missing {problem.Path} in {file.Path}.",
                            [new Evidence(file.Path, flow.Range.Start.Line)]
                        )
                    );
                    continue;
                }
                if (value.FlowType is null)
                    continue;

                var where = new Evidence(file.Path, flow.Range.Start.Line, value.Id);
                v7.RemoveFlowType(flow);
                run.Report(
                    Finding.Changed(
                        "process.flowTypeRemoved",
                        $"Removed flow type '{value.FlowType}' from '{value.Id}'.",
                        [where]
                    )
                );
                if (value.FlowType != "AbandonCurrentReturnToNext")
                    continue;
                if (!read.TryFindSourceTask(flow, out var task, out var gateway))
                {
                    run.Report(
                        Finding.Failed(
                            "process.unknownSource",
                            $"Cannot trace flow '{value.Id}' back to one task. Check the incoming flows of its gateways.",
                            [where]
                        )
                    );
                    continue;
                }

                if (gateway is not null)
                {
                    var site = new Evidence(file.Path, gateway.Range.Start.Line, value.Source);
                    if (defaults.Add(gateway) && v8.TrySetDefault(gateway, value.Id))
                        run.Report(
                            Finding.Changed(
                                "process.defaultFlow",
                                $"Set '{value.Id}' as the default flow of gateway '{value.Source}'.",
                                [site]
                            )
                        );
                    else
                        run.Report(
                            Finding.Warning(
                                "process.existingDefault",
                                $"Gateway '{value.Source}' already has a default flow. Check it, correct it if needed and test the process.",
                                [site]
                            )
                        );
                }

                reject.Add(task);
                v8.SetCondition(flow, """["equals", ["gatewayAction"],"reject"]""");
                run.Report(
                    Finding.Changed("process.rejectCondition", $"Set flow '{value.Id}' to run on reject.", [where])
                );
                run.Report(
                    Finding.Warning(
                        "process.checkReject",
                        $"Flow '{value.Id}' used AbandonCurrentReturnToNext. Check the reject action on the source task, test the process and update the layouts to use ActionButtons. See docs.altinn.studio for v8 actions.",
                        [where, new Evidence(file.Path, task.Range.Start.Line)]
                    )
                );
            }

            foreach (var task in file.Document.Tasks)
            {
                var type = read.TaskTypeAttribute(task);
                var actions = new List<string>();
                if (type == "confirmation")
                    actions.Add("confirm");
                if (reject.Contains(task))
                    actions.Add("reject");
                if (type is null && actions.Count == 0)
                    continue;

                var where = new Evidence(file.Path, task.Range.Start.Line);
                if (type is not null)
                {
                    v7.RemoveTaskType(task);
                    run.Report(
                        Finding.Changed(
                            "process.taskType",
                            $"Moved task type '{type}' from the attribute to the task extension in {file.Path}.",
                            [where]
                        )
                    );
                }
                var added = v8.SetTaskExtension(task, type, [.. actions]);
                foreach (var action in added)
                    run.Report(
                        Finding.Changed(
                            "process.taskAction",
                            $"Added the '{action}' action to the task in {file.Path}.",
                            [where]
                        )
                    );
            }
        });
    }
}
