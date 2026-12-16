using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Replaces the deprecated v8 <c>eFormidling</c> block in <c>applicationmetadata.json</c> and the
/// <c>AppSettings:EnableEFormidling</c> gate in <c>appsettings*.json</c> with an <c>eFormidling</c> service task in
/// <c>process.bpmn</c> after <c>sendAfterTaskId</c> (or after the <c>PdfTask_&lt;taskId&gt;</c> inserted for it),
/// expressing environment gating with <c>&lt;altinn:disabled&gt;</c> elements and pinning downstream conditional
/// gateways' <c>connectedDataTypeId</c>.
/// </summary>
internal sealed class EFormidlingServiceTasks : IMigration
{
    private const string ServiceTaskName = "Send med eFormidling";

    // ASPNETCORE_ENVIRONMENT names mapped to the Altinn hosting environments used by the BPMN 'env' attribute.
    // Mirrors AltinnEnvironments in Altinn.App.Core.
    private static readonly Dictionary<string, string> _environmentBuckets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["development"] = "development",
        ["dev"] = "development",
        ["local"] = "development",
        ["localtest"] = "development",
        ["staging"] = "staging",
        ["test"] = "staging",
        ["at22"] = "staging",
        ["at23"] = "staging",
        ["at24"] = "staging",
        ["tt02"] = "staging",
        ["yt01"] = "staging",
        ["production"] = "production",
        ["prod"] = "production",
        ["produksjon"] = "production",
    };

    public string Id => "app.eFormidlingServiceTasks";
    public string Name => "eFormidling service tasks";
    public string CleanMessage => "No legacy eFormidling configuration remains";

    public void Define(MigrationBuilder migration)
    {
        var metadata = migration.Edits(FormsAppFiles.Metadata);
        var process = migration.Edits(FormsAppFiles.Process);
        var settings = migration.Edits(FormsAppFiles.AppSettings);
        var uiSettings = migration.Reads(FormsAppFiles.UiFolderSettings);
        var layoutSets = migration.Reads(FormsAppFiles.LayoutSets);
        var code = migration.ReadsSource(FormsAppFiles.Code);

        migration.Runs(run =>
        {
            if (run.Open(metadata) is not { } metadataFile)
            {
                run.Report(
                    Finding.Warning(
                        "eformidling.missingMetadata",
                        $"Could not find {AppPaths.Metadata}; skipped eFormidling migration.",
                        [MetadataEvidence(AppPath.Parse(AppPaths.Metadata))]
                    )
                );
                return;
            }

            var v8Metadata = new V8ApplicationMetadataParser(metadataFile.Document);
            var writeV8Metadata = new V8ApplicationMetadataWriter(metadataFile.Edit);
            if (!v8Metadata.TryParseEFormidling(out var config, out var problem))
            {
                if (problem.Path == "/eFormidling" && problem.Kind == AppFileProblemKind.Repeated)
                {
                    run.Report(
                        Finding.Manual(
                            "metadata.duplicateEFormidling",
                            $"Keep one eFormidling configuration in {metadataFile.Path} and rerun the upgrade.",
                            [MetadataEvidence(metadataFile.Path)]
                        )
                    );
                }
                else
                {
                    run.Report(Finding.Unreadable(metadataFile.Path, problem));
                }

                return;
            }

            if (config is null || config.IsEmpty)
            {
                if (writeV8Metadata.RemoveEFormidling())
                {
                    run.Report(
                        Finding.Warning(
                            "eformidling.emptyBlock",
                            "Removed an empty legacy eFormidling block from applicationmetadata.json; no eFormidling "
                                + "service task was added.",
                            [MetadataEvidence(metadataFile.Path)]
                        )
                    );
                }

                return;
            }

            if (config.UnknownProperties.Count > 0)
            {
                run.Report(
                    Finding.Warning(
                        "eformidling.unknownMetadataFields",
                        $"The eFormidling block contains unrecognized property{(config.UnknownProperties.Count == 1 ? "y" : "ies")} "
                            + $"[{string.Join(", ", config.UnknownProperties)}] that will not be migrated.",
                        [.. config.UnknownProperties.Select(name => MetadataEvidence(metadataFile.Path, name))]
                    )
                );
            }

            if (string.IsNullOrWhiteSpace(config.SendAfterTaskId))
            {
                run.Report(
                    Finding.Manual(
                        "eformidling.missingSourceTaskId",
                        "The legacy eFormidling configuration has no sendAfterTaskId, so there is no task to attach "
                            + "the eFormidling service task to (the legacy backend never sent a shipment for this "
                            + "configuration). Left applicationmetadata.json unchanged - add an 'eFormidling' service "
                            + "task manually or remove the eFormidling block.",
                        [MetadataEvidence(metadataFile.Path, "sendAfterTaskId")]
                    )
                );
                return;
            }

            if (run.Open(process) is not { } processFile)
            {
                run.Report(
                    Finding.Manual(
                        "eformidling.missingProcess",
                        "applicationmetadata.json configures legacy eFormidling, but config/process/process.bpmn "
                            + "was not found; cannot add the eFormidling service task. Left applicationmetadata.json "
                            + "unchanged.",
                        [
                            MetadataEvidence(metadataFile.Path, "sendAfterTaskId"),
                            new Evidence(AppPath.Parse(AppPaths.Process)),
                        ]
                    )
                );
                return;
            }

            var settingsFiles = run.Open(settings);
            var settingsFindings = new List<Finding>();
            var gate = ReadGate(settingsFiles, settingsFindings);
            var gatewayDataTypeId = FindDataTypeForTask(
                config.SendAfterTaskId,
                run.Read(uiSettings),
                run.Read(layoutSets),
                run
            );

            var outcome = InsertServiceTask(
                processFile,
                metadataFile.Path,
                config.SendAfterTaskId,
                gatewayDataTypeId,
                config,
                gate,
                run
            );

            if (outcome is InsertOutcome.Blocked blocked)
            {
                run.Report(blocked.Cause);
                run.Report(
                    Finding.Manual(
                        "eformidling.insertTask",
                        "Left the eFormidling block in applicationmetadata.json unchanged because the eFormidling "
                            + "service task could not be inserted automatically. Add the service task manually (or fix "
                            + "the process) and re-run the upgrade to strip the block.",
                        [MetadataEvidence(metadataFile.Path), .. blocked.Cause.Evidence]
                    )
                );
                return;
            }

            if (outcome is InsertOutcome.Installed { Created: true } installed && !gate.EnabledEverywhere)
            {
                var (codeId, message) = gate.EnabledAnywhere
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
                run.Report(Finding.Warning(codeId, message, [new Evidence(processFile.Path, 0, installed.TaskId)]));
            }

            writeV8Metadata.RemoveEFormidling();
            foreach (var settingsFile in settingsFiles)
                new AppSettingsWriter(settingsFile.Document, settingsFile.Edit).Remove(V8Settings.EnableEFormidling);

            foreach (var finding in settingsFindings)
                run.Report(finding);

            if (config.ServiceId is not null)
            {
                run.Report(
                    Finding.Warning(
                        "eformidling.droppedServiceId",
                        $"The legacy eFormidling serviceId ('{config.ServiceId}') has no equivalent in the v9 service "
                            + "task configuration and was dropped - the eFormidling integration point resolves the "
                            + "service from the receiver's capabilities.",
                        [MetadataEvidence(metadataFile.Path, "serviceId")]
                    )
                );
            }

            if (gate.EnabledAnywhere && !AppRegistersEFormidlingServices(run.Read(code)))
            {
                run.Report(
                    Finding.Warning(
                        "eformidling.missingRegistration",
                        "Could not find an eFormidling registration in the app's C# code. The v9 eFormidling "
                            + "service task fails at runtime without it - make sure Program.cs registers the services "
                            + "with AddEFormidling().WithMetadata<T>() (and that T implements IEFormidlingMetadata).",
                        [new Evidence(AppPath.Parse(AppPaths.App), 0, "AddEFormidling")]
                    )
                );
            }
        });
    }

    private sealed record EFormidlingGate(bool Development, bool Staging, bool Production)
    {
        public bool EnabledAnywhere => Development || Staging || Production;

        public bool EnabledEverywhere => Development && Staging && Production;

        public ValueList<string> DisabledEnvironments()
        {
            var disabled = new List<string>(3);
            if (!Development)
                disabled.Add("development");
            if (!Staging)
                disabled.Add("staging");
            if (!Production)
                disabled.Add("production");
            return [.. disabled];
        }
    }

    private abstract record InsertOutcome
    {
        public sealed record Installed(string TaskId, bool Created) : InsertOutcome;

        public sealed record Blocked(Finding Cause) : InsertOutcome;
    }

    private sealed record FlowInfo(SequenceFlowEntry Entry, V9SequenceFlow Parsed);

    private static EFormidlingGate ReadGate(ValueList<OpenFile<AppSettingsDocument>> files, List<Finding> findings)
    {
        var baseFile = files.FirstOrDefault(file =>
            file.Path.FileName.Equals(AppPaths.AppSettingsFileName, StringComparison.OrdinalIgnoreCase)
        );
        var baseValue = baseFile is not null && ReadFlag(baseFile, findings) == true;
        var overrides = new Dictionary<string, (bool Enabled, AppPath Path)>(StringComparer.Ordinal);

        foreach (var file in files)
        {
            var environmentName = GetEnvironmentName(file.Path);
            if (environmentName is null)
                continue;

            var value = ReadFlag(file, findings);
            if (value is null)
                continue;

            if (!_environmentBuckets.TryGetValue(environmentName, out var bucket))
            {
                if (value != baseValue)
                {
                    findings.Add(
                        Finding.Warning(
                            "eformidling.unmappedEnvironment",
                            $"{file.Path.FileName} sets {V8Settings.EnableEFormidling.Key} to {value.Value} but the "
                                + $"'{environmentName}' environment does not map to a known Altinn hosting environment. "
                                + "The value was ignored - adjust <altinn:disabled> on the eFormidling service task "
                                + "manually if needed.",
                            [GateEvidence(file.Path)]
                        )
                    );
                }

                continue;
            }

            if (overrides.TryGetValue(bucket, out var existing) && existing.Enabled != value)
            {
                findings.Add(
                    Finding.Warning(
                        "eformidling.conflictingEnvironment",
                        $"Multiple appsettings files disagree about {V8Settings.EnableEFormidling.Key} for the "
                            + $"'{bucket}' hosting environment. Treated it as enabled - adjust <altinn:disabled> on "
                            + "the eFormidling service task manually if needed.",
                        [GateEvidence(existing.Path), GateEvidence(file.Path)]
                    )
                );
                if (!existing.Enabled)
                    overrides[bucket] = (true, file.Path);
                continue;
            }

            overrides[bucket] = (value.Value, file.Path);
        }

        bool Enabled(string environment) =>
            overrides.TryGetValue(environment, out var setting) ? setting.Enabled : baseValue;
        return new EFormidlingGate(Enabled("development"), Enabled("staging"), Enabled("production"));
    }

    private static bool? ReadFlag(OpenFile<AppSettingsDocument> file, List<Finding> findings)
    {
        var parser = new AppSettingsParser(file.Document);
        if (parser.TryParse(V8Settings.EnableEFormidling, out var value, out var problem))
            return value?.Value;

        findings.Add(
            Finding.Warning(
                "eformidling.invalidGate",
                $"{V8Settings.EnableEFormidling.Key} in {file.Path.FileName} has an unexpected value; treated it as unset.",
                [GateEvidence(file.Path, problem.Range.Start.Line)]
            )
        );
        return null;
    }

    private static string? GetEnvironmentName(AppPath path)
    {
        var name = path.FileName;
        const string prefix = "appsettings.";
        const string suffix = ".json";
        if (name.Length <= prefix.Length + suffix.Length)
            return null;

        return name[prefix.Length..^suffix.Length];
    }

    private static string? FindDataTypeForTask(
        string taskId,
        ValueList<ReadFile<FormsUiSettingsDocument>> uiSettings,
        ReadFile<FormsLayoutSetsDocument>? layoutSets,
        MigrationRun run
    )
    {
        if (IsPlainFolderName(taskId))
        {
            var expectedPath = $"{AppPaths.Ui}/{taskId}/{AppPaths.TaskSettingsFileName}";
            var settingsFile = uiSettings.FirstOrDefault(file =>
                file.Path.Value.Equals(expectedPath, StringComparison.Ordinal)
            );
            if (settingsFile is not null)
            {
                if (!new V9UiSettingsParser(settingsFile.Document).TryParse(out var parsed, out var problem))
                {
                    run.Report(
                        Finding.Warning(
                            "process.unreadableModelSettings",
                            $"{settingsFile.Path} is not valid JSON for task settings or has ambiguous declarations, "
                                + $"so the data model of task '{taskId}' was not read from it.",
                            [new Evidence(settingsFile.Path, problem.Range.Start.Line, "defaultDataType")]
                        )
                    );
                }
                else if (!string.IsNullOrWhiteSpace(parsed.DefaultDataType))
                {
                    return parsed.DefaultDataType;
                }
            }
        }

        if (layoutSets is null)
            return null;

        var parser = new V8LayoutSetsParser(layoutSets.Document);
        foreach (var entry in layoutSets.Document.Sets)
        {
            if (parser.TryParse(entry, out var set, out _) && set.Tasks.Contains(taskId))
                return string.IsNullOrWhiteSpace(set.DataType) ? null : set.DataType;
        }

        return null;
    }

    private static InsertOutcome InsertServiceTask(
        OpenFile<FormsProcessDocument> processFile,
        AppPath metadataPath,
        string sendAfterTaskId,
        string? gatewayDataTypeId,
        V8EFormidling config,
        EFormidlingGate gate,
        MigrationRun run
    )
    {
        var doc = processFile.Document;
        var v9 = new V9ProcessParser(doc);
        var writer = new V9ProcessWriter(processFile.Edit);

        var elementsById = doc
            .Elements.Where(e => e.Id is not null)
            .GroupBy(e => e.Id ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var parsedTasks = new List<(ProcessTaskEntry Entry, V9ProcessTask Parsed)>();
        var parsedTasksById = new Dictionary<string, (ProcessTaskEntry Entry, V9ProcessTask Parsed)>(
            StringComparer.Ordinal
        );
        foreach (var task in doc.Tasks)
        {
            if (v9.TryParse(task, out var parsed, out _))
            {
                parsedTasks.Add((task, parsed));
                parsedTasksById.TryAdd(parsed.Id, (task, parsed));
            }
        }

        var gatewaysById = new Dictionary<string, (ExclusiveGatewayEntry Entry, V9ExclusiveGateway Parsed)>(
            StringComparer.Ordinal
        );
        foreach (var gateway in doc.ExclusiveGateways)
        {
            if (v9.TryParse(gateway, out var parsed, out _))
                gatewaysById.TryAdd(parsed.Id, (gateway, parsed));
        }

        var outgoingBySource = BuildOutgoingFlows(doc, v9);
        var incomingByTarget = BuildIncomingFlows(doc, v9);

        var eFormidlingTaskId = $"EFormidlingTask_{sendAfterTaskId}";
        if (!elementsById.TryGetValue(sendAfterTaskId, out var anchorMatches) || anchorMatches.Count != 1)
        {
            return new InsertOutcome.Blocked(
                Finding.Warning(
                    "eformidling.missingSourceTask",
                    $"Task '{sendAfterTaskId}' (the legacy eFormidling sendAfterTaskId) was not found in the "
                        + "process file. Skipped eFormidling service task insertion.",
                    [MetadataEvidence(metadataPath, "sendAfterTaskId"), new Evidence(processFile.Path)]
                )
            );
        }

        var anchor = anchorMatches[0];
        var anchorFlows = outgoingBySource.TryGetValue(sendAfterTaskId, out var sourceFlows) ? sourceFlows : [];
        var pdfTaskId = PdfProcessPlanner.PdfTaskIdFor(sendAfterTaskId);
        if (
            anchorFlows.Count == 1
            && LeadsToPdfTask(anchorFlows[0], pdfTaskId, elementsById, outgoingBySource, incomingByTarget)
            && elementsById.TryGetValue(pdfTaskId, out var pdfMatches)
            && pdfMatches.Count == 1
        )
        {
            anchor = pdfMatches[0];
            anchorFlows = outgoingBySource.TryGetValue(pdfTaskId, out var pdfFlows) ? pdfFlows : [];
        }

        var anchorId = anchor.Id ?? sendAfterTaskId;
        if (anchorFlows.Count != 1)
        {
            return new InsertOutcome.Blocked(
                Finding.Warning(
                    "eformidling.outgoingFlows",
                    $"Task '{anchorId}' has {anchorFlows.Count} outgoing sequence flows (expected exactly 1). "
                        + "Skipped automatic eFormidling service task insertion - please add an 'eFormidling' "
                        + "service task manually.",
                    [new Evidence(processFile.Path, anchor.Range.Start.Line, anchorId)]
                )
            );
        }

        var flow = anchorFlows[0];
        if (flow.Parsed.Id is not { Length: > 0 } flowId)
        {
            return new InsertOutcome.Blocked(
                Finding.Warning(
                    "eformidling.conflictingTask",
                    $"The outgoing sequence flow from '{anchorId}' has no id. Add the eFormidling service task manually.",
                    [new Evidence(processFile.Path, flow.Entry.Range.Start.Line, anchorId)]
                )
            );
        }

        var originalTarget = flow.Parsed.Target;
        var serviceTaskConfig = new V9ServiceTaskConfig.EFormidling(
            new V9EFormidlingConfig(
                DisabledEverywhere: !gate.EnabledAnywhere,
                DisabledEnvironments: gate.EnabledAnywhere && !gate.EnabledEverywhere
                    ? gate.DisabledEnvironments()
                    : [],
                Receiver: config.Receiver,
                Process: config.Process,
                Standard: config.Standard,
                TypeVersion: config.TypeVersion,
                Type: config.Type,
                SecurityLevel: config.SecurityLevel,
                DpfShipmentType: config.DpfShipmentType,
                DataTypes: config.DataTypes
            )
        );

        if (elementsById.TryGetValue(eFormidlingTaskId, out var existing) && existing.Count > 0)
        {
            if (
                originalTarget == eFormidlingTaskId
                && existing.Count == 1
                && parsedTasksById.TryGetValue(eFormidlingTaskId, out var existingTask)
                && existingTask.Parsed.Element == ProcessTaskElement.ServiceTask
                && v9.HasTaskExtension(existingTask.Entry, serviceTaskConfig)
                && outgoingBySource.TryGetValue(eFormidlingTaskId, out var existingOut)
                && existingOut.Count == 1
            )
            {
                run.Report(
                    Finding.Warning(
                        "eformidling.alreadyPresent",
                        $"Task '{sendAfterTaskId}' already migrated to '{eFormidlingTaskId}'.",
                        [new Evidence(processFile.Path, existingTask.Entry.Range.Start.Line, eFormidlingTaskId)]
                    )
                );
                return new InsertOutcome.Installed(eFormidlingTaskId, Created: false);
            }

            return new InsertOutcome.Blocked(
                Finding.Warning(
                    "eformidling.conflictingTask",
                    $"The existing element '{eFormidlingTaskId}' does not match the expected eFormidling service task "
                        + $"after '{anchorId}'. Check its placement and configuration before removing the legacy settings.",
                    [new Evidence(processFile.Path, 0, eFormidlingTaskId), new Evidence(processFile.Path, 0, anchorId)]
                )
            );
        }

        var newFlowId = $"Flow_{eFormidlingTaskId}_to_{originalTarget}";
        if (elementsById.ContainsKey(newFlowId))
        {
            return new InsertOutcome.Blocked(
                Finding.Warning(
                    "eformidling.flowCollision",
                    $"The flow id '{newFlowId}' is already in use. Resolve the collision before rerunning.",
                    [new Evidence(processFile.Path, 0, newFlowId)]
                )
            );
        }

        WarnAboutMissingRequiredFields(metadataPath, config, run);
        WarnAboutExistingEFormidlingTasks(processFile.Path, parsedTasks, run);

        writer.InsertServiceTask(flow.Entry, anchor, eFormidlingTaskId, ServiceTaskName, newFlowId, serviceTaskConfig);

        EnsureGatewayDataTypes(
            processFile.Path,
            writer,
            originalTarget,
            sendAfterTaskId,
            gatewayDataTypeId,
            gatewaysById,
            outgoingBySource,
            visited: [],
            run
        );

        if (doc.HasDiagram)
        {
            if (writer.TryAddDiagramTaskAndEdge(anchorId, eFormidlingTaskId, flowId, newFlowId, originalTarget))
            {
                run.Report(
                    Finding.Warning(
                        "eformidling.reviewDiagram",
                        "The process has a BPMN diagram. The diagram shape for the inserted eFormidling service task "
                            + "was added below its source task with best-effort placement - open the process in Altinn "
                            + "Studio Designer to auto-arrange the layout if desired.",
                        [new Evidence(processFile.Path, 0, eFormidlingTaskId)]
                    )
                );
            }
            else
            {
                run.Report(
                    Finding.Warning(
                        "eformidling.missingShape",
                        $"Could not find a diagram shape for task '{anchorId}'; skipped adding a shape for "
                            + $"'{eFormidlingTaskId}'. The process is valid but the diagram is incomplete - regenerate the "
                            + "layout in Designer.",
                        [new Evidence(processFile.Path, 0, anchorId)]
                    )
                );
            }
        }

        return new InsertOutcome.Installed(eFormidlingTaskId, Created: true);
    }

    private static void WarnAboutMissingRequiredFields(AppPath metadataPath, V8EFormidling config, MigrationRun run)
    {
        var missing = new List<string>(5);
        if (config.Process is null)
            missing.Add("process");
        if (config.Standard is null)
            missing.Add("standard");
        if (config.TypeVersion is null)
            missing.Add("typeVersion");
        if (config.Type is null)
            missing.Add("type");
        if (config.SecurityLevel is null)
            missing.Add("securityLevel");

        if (missing.Count == 0)
            return;

        run.Report(
            Finding.Warning(
                "eformidling.missingRequiredFields",
                "The legacy eFormidling configuration is missing value(s) the v9 service task requires: "
                    + $"[{string.Join(", ", missing)}]. The service task was added without them and "
                    + "will fail configuration validation at runtime - set the missing "
                    + "<altinn:eFormidlingConfig> element(s) in process.bpmn.",
                [.. missing.Select(name => MetadataEvidence(metadataPath, name))]
            )
        );
    }

    private static void WarnAboutExistingEFormidlingTasks(
        AppPath processPath,
        List<(ProcessTaskEntry Entry, V9ProcessTask Parsed)> tasks,
        MigrationRun run
    )
    {
        var existing = tasks
            .Where(t => t.Parsed.Element == ProcessTaskElement.ServiceTask && t.Parsed.TaskType == "eFormidling")
            .ToList();
        if (existing.Count == 0)
            return;

        run.Report(
            Finding.Warning(
                "eformidling.existingTasks",
                $"The process already contains eFormidling service task(s) [{string.Join(", ", existing.Select(t => t.Parsed.Id))}]. "
                    + "The legacy configuration in applicationmetadata.json would have sent a shipment in "
                    + "addition to those tasks, so a migrated service task was still inserted - remove one of "
                    + "them if a single shipment is intended.",
                [.. existing.Select(t => new Evidence(processPath, t.Entry.Range.Start.Line, t.Parsed.Id))]
            )
        );
    }

    private static bool LeadsToPdfTask(
        FlowInfo flow,
        string pdfTaskId,
        Dictionary<string, List<ProcessElementEntry>> elementsById,
        Dictionary<string, List<FlowInfo>> outgoingBySource,
        Dictionary<string, List<FlowInfo>> incomingByTarget
    )
    {
        var targetId = flow.Parsed.Target;
        if (targetId == pdfTaskId)
            return true;

        return elementsById.TryGetValue(targetId, out var targets)
            && targets.Count > 0
            && targets[0].LocalName == "exclusiveGateway"
            && incomingByTarget.TryGetValue(targetId, out var incoming)
            && incoming.Count == 1
            && outgoingBySource.TryGetValue(targetId, out var outgoing)
            && outgoing.Exists(f => f.Parsed.Target == pdfTaskId);
    }

    private static void EnsureGatewayDataTypes(
        AppPath processPath,
        V9ProcessWriter writer,
        string elementId,
        string sourceTaskId,
        string? dataTypeId,
        Dictionary<string, (ExclusiveGatewayEntry Entry, V9ExclusiveGateway Parsed)> gatewaysById,
        Dictionary<string, List<FlowInfo>> outgoingBySource,
        HashSet<string> visited,
        MigrationRun run
    )
    {
        if (!gatewaysById.TryGetValue(elementId, out var gateway) || !visited.Add(elementId))
            return;

        var outgoing = outgoingBySource.TryGetValue(elementId, out var list) ? list : [];
        var hasConditions = outgoing.Exists(f => f.Parsed.ConditionExpression is not null);
        if (hasConditions && gateway.Parsed.ConnectedDataTypeId is null)
        {
            if (dataTypeId is null)
            {
                run.Report(
                    Finding.Warning(
                        "eformidling.unknownGatewayModel",
                        $"Gateway '{elementId}' evaluates expressions and previously inferred its data model "
                            + $"from task '{sourceTaskId}', which the inserted eFormidling service task now "
                            + "precedes. The task's UI settings name no data model, so nothing was pinned - set "
                            + "<altinn:connectedDataTypeId> on the gateway if its expressions read the data model "
                            + "without naming a data type.",
                        [new Evidence(processPath, gateway.Entry.Range.Start.Line, elementId)]
                    )
                );
            }
            else
            {
                writer.SetGatewayConnectedDataType(gateway.Entry, dataTypeId);
                run.Report(
                    Finding.Warning(
                        "eformidling.pinnedGatewayModel",
                        $"Gateway '{elementId}' evaluates expressions and previously inferred its data model "
                            + $"from task '{sourceTaskId}', which the inserted eFormidling service task now "
                            + $"precedes. Set <altinn:connectedDataTypeId>{dataTypeId}</altinn:connectedDataTypeId> "
                            + "on the gateway, the data model of the task's UI settings (its layout set in v8), to "
                            + "preserve that behavior.",
                        [new Evidence(processPath, gateway.Entry.Range.Start.Line, elementId)]
                    )
                );
            }
        }

        foreach (var flow in outgoing)
        {
            EnsureGatewayDataTypes(
                processPath,
                writer,
                flow.Parsed.Target,
                sourceTaskId,
                dataTypeId,
                gatewaysById,
                outgoingBySource,
                visited,
                run
            );
        }
    }

    private static Dictionary<string, List<FlowInfo>> BuildOutgoingFlows(
        FormsProcessDocument document,
        V9ProcessParser parser
    )
    {
        var map = new Dictionary<string, List<FlowInfo>>(StringComparer.Ordinal);
        foreach (var entry in document.SequenceFlows)
        {
            if (!parser.TryParse(entry, out var parsed, out _))
                continue;
            if (!map.TryGetValue(parsed.Source, out var list))
            {
                list = [];
                map.Add(parsed.Source, list);
            }

            list.Add(new FlowInfo(entry, parsed));
        }

        return map;
    }

    private static Dictionary<string, List<FlowInfo>> BuildIncomingFlows(
        FormsProcessDocument document,
        V9ProcessParser parser
    )
    {
        var map = new Dictionary<string, List<FlowInfo>>(StringComparer.Ordinal);
        foreach (var entry in document.SequenceFlows)
        {
            if (!parser.TryParse(entry, out var parsed, out _))
                continue;
            if (!map.TryGetValue(parsed.Target, out var list))
            {
                list = [];
                map.Add(parsed.Target, list);
            }

            list.Add(new FlowInfo(entry, parsed));
        }

        return map;
    }

    private static bool AppRegistersEFormidlingServices(ValueList<CSharpSource> codeFiles)
    {
        foreach (var file in codeFiles)
        {
            if (IsBuildOutput(file.Path))
                continue;
            if (file.Root.ToFullString().Contains("AddEFormidling", StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool IsBuildOutput(AppPath path)
    {
        var value = path.Value;
        return value.StartsWith($"{AppPaths.App}/bin/", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith($"{AppPaths.App}/obj/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPlainFolderName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(['/', '\\']) < 0;

    private static Evidence MetadataEvidence(AppPath path, string? property = null) =>
        new(path, 0, property is null ? "eFormidling" : $"eFormidling.{property}");

    private static Evidence GateEvidence(AppPath path, int line = 0) =>
        new(path, line, V8Settings.EnableEFormidling.Key);
}
