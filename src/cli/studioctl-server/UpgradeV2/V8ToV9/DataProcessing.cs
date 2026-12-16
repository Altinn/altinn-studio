using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Converts v8 data processing rules (<c>ruleConnection</c>) into v9 calculation expressions in
/// <c>App/models/{dataType}.calculation.json</c> (updating <c>{dataType}.schema.json</c> where a nullable calculation
/// needs it), and converts the remaining rules into generated C# data processors under
/// <c>App/logic/ConvertedLegacyRules/</c> registered in <c>App/Program.cs</c>. Each converted rule is removed from
/// <c>RuleConfiguration.json</c>; rules that cannot be converted stay there with a Manual finding.
/// </summary>
internal sealed class DataProcessing : IMigration
{
    public string Id => "layouts.calculations";
    public string Name => "Data processing rules";
    public string CleanMessage => "No layout set has data processing rules";

    public void Define(MigrationBuilder migration)
    {
        var configurations = migration.Edits(FormsAppFiles.RuleConfigurations);
        var calculations = migration.Edits(FormsAppFiles.Calculations);
        var schemas = migration.Edits(FormsAppFiles.Schemas);
        var code = migration.Edits(V8Code.Files);
        var pages = migration.Reads(FormsAppFiles.Layouts);
        var handlers = migration.Reads(FormsAppFiles.RuleHandlers);
        var optionFiles = migration.Reads(FormsAppFiles.Options);
        var layoutSets = migration.ReadsSource(FormsAppFiles.LayoutSets);
        var metadata = migration.ReadsSource(FormsAppFiles.Metadata);
        var models = migration.ReadsSource(V8Code.DataModels);
        migration.Runs(run =>
        {
            var configFiles = run.Open(configurations);
            if (configFiles.All(file => file.Document.DataProcessing.Count == 0))
                return;

            var layoutSetDoc = run.Read(layoutSets);
            var modelInfoBySet = ResolveModels(layoutSetDoc, run.Read(metadata));
            var modelTrees = run.Read(models).Select(file => file.Root).ToList();
            var allPages = run.Read(pages);
            var allHandlers = run.Read(handlers).ToDictionary(file => file.Path, file => file);
            var rawOptions = run.Read(optionFiles)
                .Where(file => file.Path.FileName.EndsWith(".json", StringComparison.Ordinal))
                .ToDictionary(file => file.Path.FileName[..^5], StringComparer.Ordinal);
            var parsedOptions = new Dictionary<string, ValueList<FormsOption>?>(StringComparer.Ordinal);
            var openCalculations = run.Open(calculations).ToDictionary(file => file.Path);
            var openSchemas = run.Open(schemas).ToDictionary(file => file.Path);
            var openCode = run.Open(code);
            var existingCodeByPath = openCode.ToDictionary(file => file.Path);

            var writersByConfig = new Dictionary<AppPath, V8RuleConfigurationWriter>();
            var calculationInputs = new List<CalculationSetInput>();
            var loadedSets = new List<LoadedLayoutSet>();

            foreach (var configFile in configFiles)
            {
                if (configFile.Document.DataProcessing.Count == 0)
                    continue;

                var parser = new V8RuleConfigurationParser(configFile.Document);
                var parsedRules = configFile
                    .Document.DataProcessing.Select(entry =>
                        parser.TryParse(entry, out V8DataProcessingRule? rule, out _)
                            ? (Entry: entry, Rule: rule)
                            : default
                    )
                    .Where(each => each.Rule is not null)
                    .Select(each => (each.Entry, Rule: each.Rule ?? throw new InvalidOperationException()))
                    .ToList();
                if (parsedRules.Count == 0)
                    continue;

                var folder =
                    configFile.Path.Parent
                    ?? throw new InvalidOperationException("A rule configuration is in a folder.");
                var layoutSet = folder.FileName;
                var handlerPath = folder.Combine("RuleHandler.js");
                var (handler, handlerError) = ReadHandler(allHandlers, handlerPath);

                if (!modelInfoBySet.TryGetValue(layoutSet, out var modelInfo) || modelInfo.ClassRef is null)
                {
                    ReportUnresolvedSet(
                        run,
                        layoutSet,
                        configFile.Path,
                        handlerPath,
                        handler,
                        handlerError,
                        parsedRules
                    );
                    continue;
                }

                writersByConfig[configFile.Path] = new V8RuleConfigurationWriter(configFile.Edit);

                var layoutsDir = folder.Combine(AppPaths.LayoutsFolderName).Value;
                var setPages = allPages.Where(page => page.Path.Directory == layoutsDir).ToList();
                var neededFields = parsedRules
                    .SelectMany(each => each.Rule.Inputs)
                    .Where(input => !string.IsNullOrEmpty(input.Field))
                    .Select(input => RulePaths.WithoutRowIndices(input.Field))
                    .ToHashSet(StringComparer.Ordinal);
                var inputOptions = CalculationInputOptions.Load(setPages, modelInfo.DataType, neededFields, OptionList);
                var fields = DataModelFields.Of(modelTrees, modelInfo.ClassRef);

                calculationInputs.Add(
                    new CalculationSetInput(
                        layoutSet,
                        configFile.Path,
                        modelInfo.DataType,
                        fields,
                        inputOptions,
                        handler,
                        parsedRules
                    )
                );
                loadedSets.Add(
                    new LoadedLayoutSet(
                        layoutSet,
                        configFile.Path,
                        handlerPath,
                        handler,
                        handlerError,
                        modelInfo.ClassRef,
                        fields
                    )
                );
            }

            // Phase 1: Plan and write calculation expressions and nullable schema updates.
            var calculationPlan = CalculationPlanner.Plan(
                calculationInputs,
                openCalculations.ToDictionary(pair => pair.Key, pair => pair.Value.Document),
                openSchemas.ToDictionary(pair => pair.Key, pair => pair.Value.Document),
                existingCodeByPath.ToDictionary(pair => pair.Key, pair => pair.Value.Root)
            );
            ApplyCalculationPlan(run, calculations, calculationPlan, openCalculations, openSchemas, writersByConfig);

            // Phase 2: Generate and register C# data processors for remaining non-conflicting rules.
            var processorInputs = loadedSets
                .Select(set => new ProcessorSetInput(
                    set.LayoutSet,
                    set.ConfigPath,
                    set.HandlerPath,
                    set.Handler,
                    set.HandlerError,
                    set.ModelClassRef,
                    set.Fields,
                    calculationPlan.PendingByLayoutSet.GetValueOrDefault(set.LayoutSet) ?? []
                ))
                .ToList();
            var knownLayoutSets = CollectKnownLayoutSets(configFiles, allHandlers.Keys, allPages, layoutSetDoc);
            var processorPlan = ProcessorPlanner.Plan(processorInputs, knownLayoutSets, openCode, existingCodeByPath);
            ApplyProcessorPlan(run, code, processorPlan, writersByConfig);

            ValueList<FormsOption>? OptionList(string id)
            {
                if (id.Length == 0 || !rawOptions.TryGetValue(id, out var raw))
                    return null;
                if (parsedOptions.TryGetValue(id, out var cached))
                    return cached;
                ValueList<FormsOption>? parsed = FormsOptionsParser.TryParse(raw.Bytes.Span, out var options)
                    ? options
                    : null;
                parsedOptions.Add(id, parsed);
                return parsed;
            }
        });
    }

    private static void ApplyCalculationPlan(
        MigrationRun run,
        FileSetEdit<FormsCalculationsDocument> calculations,
        CalculationPlan plan,
        Dictionary<AppPath, OpenFile<FormsCalculationsDocument>> openCalculations,
        Dictionary<AppPath, OpenFile<FormsDataModelSchemaDocument>> openSchemas,
        Dictionary<AppPath, V8RuleConfigurationWriter> writersByConfig
    )
    {
        foreach (var model in plan.Models)
        {
            var schemaUpdated = false;
            if (openSchemas.TryGetValue(model.SchemaPath, out var schemaFile) && model.NullableSchemaFields.Count > 0)
                schemaUpdated = new FormsDataModelSchemaWriter(schemaFile.Edit).AllowNull([
                    .. model.NullableSchemaFields,
                ]);

            if (model.NewCalculations.Count > 0)
            {
                openCalculations.TryGetValue(model.CalculationPath, out var existingCalcFile);
                var calcFile =
                    existingCalcFile
                    ?? run.Create(calculations, model.CalculationPath, FormsCalculationsDocument.Empty);
                var calcWriter = new V9CalculationsWriter(calcFile.Edit);
                foreach (var (target, expression) in model.NewCalculations)
                    calcWriter.AddCalculation(target, expression);
            }

            foreach (var accepted in model.Accepted)
            {
                writersByConfig[accepted.ConfigPath].RemoveRule(accepted.Entry);
                var evidence = new List<Evidence>
                {
                    new(accepted.ConfigPath, accepted.Entry.Range.Start.Line, accepted.Rule.Id),
                    new(model.CalculationPath, Symbol: accepted.Target),
                };
                if (schemaUpdated && accepted.NeedsNullableSchema)
                    evidence.Add(new Evidence(model.SchemaPath, Symbol: accepted.Target));
                run.Report(
                    Finding.Changed(
                        "layouts.expressionConversions",
                        $"Converted rule '{accepted.Rule.Id}' ({accepted.Rule.Function}) in {accepted.ConfigPath} to a "
                            + $"calculation for '{accepted.Target}' in {model.CalculationPath}, and removed the rule.",
                        [.. evidence]
                    )
                );
            }
        }

        foreach (var fallback in plan.Fallbacks)
        {
            var at = new Evidence(fallback.ConfigPath, fallback.Entry.Range.Start.Line, fallback.Rule.Id);
            ValueList<Evidence> evidence = fallback.SchemaPath is { } schemaPath
                ? [at, new Evidence(schemaPath)]
                : [at];
            run.Report(
                Finding.Info(
                    "layouts.expressionFallback",
                    $"Layout set '{fallback.LayoutSet}', calculation '{fallback.Rule.Function}' ({fallback.Rule.Id}): {fallback.Problem}",
                    evidence
                )
            );
            if (fallback.Manual)
            {
                run.Report(
                    Finding.Manual(
                        "layouts.expressionConflicts",
                        $"Layout set '{fallback.LayoutSet}', rule '{fallback.Rule.Id}' ({fallback.Rule.Function}): "
                            + $"{fallback.Problem} Resolve the conflict before migrating this rule.",
                        evidence
                    )
                );
            }
        }
    }

    private static void ApplyProcessorPlan(
        MigrationRun run,
        CSharpEdit code,
        ProcessorPlan plan,
        Dictionary<AppPath, V8RuleConfigurationWriter> writersByConfig
    )
    {
        foreach (var (path, source) in plan.CreatedFiles)
            run.Create(code, path, source);

        foreach (var (configPath, entries) in plan.RulesToRemove)
        {
            var writer = writersByConfig[configPath];
            foreach (var entry in entries)
                writer.RemoveRule(entry);
        }

        foreach (var finding in plan.Findings)
            run.Report(finding);

        var registered = plan.ProgramUpdater.Apply();
        if (registered.Count > 0)
        {
            var programPath = AppPath.Parse(AppPaths.Program);
            run.Report(
                Finding.Changed(
                    "layouts.processorsRegistered",
                    $"Registered {string.Join(", ", registered)} in {programPath}.",
                    [.. registered.Select(name => new Evidence(programPath, Symbol: name))]
                )
            );
        }
    }

    private static (RuleHandler? Handler, string? Error) ReadHandler(
        Dictionary<AppPath, RawSource> allHandlers,
        AppPath handlerPath
    )
    {
        if (!allHandlers.TryGetValue(handlerPath, out var rawHandler))
            return (null, "RuleHandler.js was not found");
        if (!TextContent.TryDecode(rawHandler.Bytes.Span, out var script))
            return (null, "RuleHandler.js is not UTF-8");
        var handler = RuleHandler.Read(script.Value, out var error);
        return (handler, error);
    }

    private static void ReportUnresolvedSet(
        MigrationRun run,
        string layoutSet,
        AppPath configPath,
        AppPath handlerPath,
        RuleHandler? handler,
        string? handlerError,
        List<(RuleEntry Entry, V8DataProcessingRule Rule)> parsedRules
    )
    {
        foreach (var (entry, rule) in parsedRules)
        {
            var at = new Evidence(configPath, entry.Range.Start.Line, rule.Id);
            if (handler is null)
            {
                run.Report(
                    Finding.Manual(
                        "layouts.processorHandler",
                        $"Layout set '{layoutSet}', rule '{rule.Id}' ({rule.Function}): "
                            + $"{handlerError ?? "RuleHandler.js could not be read"}, so the data "
                            + "processing rule could not be converted.",
                        [at, new Evidence(handlerPath)]
                    )
                );
            }
            else
            {
                run.Report(
                    Finding.Manual(
                        "layouts.processorModel",
                        $"Layout set '{layoutSet}', rule '{rule.Id}' ({rule.Function}): the data model could "
                            + "not be resolved, so the data processing rule was kept for manual migration.",
                        [at]
                    )
                );
            }
        }
    }

    private static HashSet<string> CollectKnownLayoutSets(
        IReadOnlyList<OpenFile<FormsRuleConfigurationDocument>> configFiles,
        IEnumerable<AppPath> handlerPaths,
        IReadOnlyList<ReadFile<FormsLayoutDocument>> allPages,
        ReadFile<FormsLayoutSetsDocument>? layoutSetDoc
    )
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var configFile in configFiles)
        {
            if (configFile.Path.Parent is { } folder)
                known.Add(folder.FileName);
        }
        foreach (var handlerPath in handlerPaths)
        {
            if (handlerPath.Parent is { Parent.Value: AppPaths.Ui } folder)
                known.Add(folder.FileName);
        }
        foreach (var page in allPages)
        {
            if (
                page.Path.Parent is
                { FileName: AppPaths.LayoutsFolderName, Parent: { Parent.Value: AppPaths.Ui } folder }
            )
                known.Add(folder.FileName);
        }
        if (layoutSetDoc is not null)
        {
            var setParser = new V8LayoutSetsParser(layoutSetDoc.Document);
            foreach (var entry in layoutSetDoc.Document.Sets)
            {
                if (setParser.TryParse(entry, out var set, out _))
                    known.Add(set.Id);
            }
        }
        return known;
    }

    private static Dictionary<string, (string DataType, string? ClassRef)> ResolveModels(
        ReadFile<FormsLayoutSetsDocument>? layoutSets,
        ReadFile<FormsApplicationMetadataDocument>? metadata
    )
    {
        var classes = new Dictionary<string, List<string?>>(StringComparer.Ordinal);
        if (metadata is not null)
        {
            var parser = new V8ApplicationMetadataParser(metadata.Document);
            foreach (var entry in metadata.Document.DataTypes)
            {
                if (parser.TryParse(entry, out var dataType, out _))
                {
                    if (!classes.TryGetValue(dataType.Id, out var found))
                    {
                        found = [];
                        classes.Add(dataType.Id, found);
                    }
                    found.Add(dataType.ClassRef);
                }
            }
        }

        var sets = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        if (layoutSets is null)
            return sets;
        var setParser = new V8LayoutSetsParser(layoutSets.Document);
        foreach (var entry in layoutSets.Document.Sets)
        {
            if (
                setParser.TryParse(entry, out var set, out _)
                && set.DataType is { Length: > 0 } dataType
                && !sets.ContainsKey(set.Id)
            )
            {
                var classRef =
                    classes.GetValueOrDefault(dataType) is [var single] && !string.IsNullOrEmpty(single)
                        ? single
                        : null;
                sets.Add(set.Id, (dataType, classRef));
            }
        }
        return sets;
    }

    private sealed record LoadedLayoutSet(
        string LayoutSet,
        AppPath ConfigPath,
        AppPath HandlerPath,
        RuleHandler? Handler,
        string? HandlerError,
        string ModelClassRef,
        DataModelFields? Fields
    );
}
