using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration.CalculationExpressions;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration.DataProcessingRules;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

internal static class DataProcessorMigration
{
    internal static MigrationResult Convert(
        MigrationContext context,
        LegacyRuleInputs inputs,
        HashSet<string> layoutSetsToKeep
    )
    {
        var projectFolder = context.Root;
        var log = new MigrationLog();
        // Calculations across different layout sets can write the same model field. Until all
        // inputs can be inspected, preserve the entire set and defer processor generation.
        var unreadable = inputs.Sets.Where(set => set.Rules is null).ToArray();
        if (unreadable.Length > 0)
        {
            layoutSetsToKeep.UnionWith(inputs.Sets.Select(set => set.Name));
            const string guidance =
                "Fix malformed or duplicate entries in RuleConfiguration.json and rerun the upgrade. All calculation sources were kept.";
            log.Todo(guidance);
            log.DescribeStep([
                new UpgradeFinding(
                    "v9.rules.unreadable",
                    "Layouts",
                    "repairConfiguration",
                    "",
                    UpgradeSeverity.Manual,
                    "Fix rule configuration before converting calculations",
                    guidance,
                    [
                        .. unreadable.Select(set => new UpgradeEvidence(
                            Path.GetRelativePath(projectFolder, Path.Join(set.Folder, "RuleConfiguration.json"))
                                .Replace(Path.DirectorySeparatorChar, '/'),
                            0,
                            ""
                        )),
                    ]
                ),
            ]);
            return log.Result;
        }
        var expressions = CalculationMigration.Migrate(projectFolder, context.Edits, log.Warning, inputs);
        var expressionCount = expressions.ConvertedRules.Values.Sum(rules => rules.Count);
        if (expressionCount > 0)
            log.Ok($"Converted {expressionCount} calculation(s) to data model expressions");
        foreach (var reason in expressions.FallbackReasons)
            log.Info($"[Expression conversion skipped] {reason}");

        var collidingProcessorNames = inputs
            .Sets.Where(set =>
            {
                var layout = set.Name;
                var existingProcessor = File.Exists(
                    Path.Combine(
                        projectFolder,
                        "App",
                        "logic",
                        "ConvertedLegacyRules",
                        CSharpCodeGenerator.ProcessorClassName(layout) + ".cs"
                    )
                );
                if (set.Rules?.RuleConnection is not { Count: > 0 } rules)
                    return existingProcessor;
                expressions.ConvertedRules.TryGetValue(layout, out var converted);
                expressions.ManualRules.TryGetValue(layout, out var manual);
                return rules.Keys.Any(id => converted?.Contains(id) != true && manual?.Contains(id) != true)
                    || existingProcessor;
            })
            .GroupBy(set => CSharpCodeGenerator.ProcessorClassName(set.Name), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var totalProcessed = 0;
        var generationFailed = false;
        var messages = new List<UpgradeMessage>();

        foreach (var set in inputs.Sets)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (set.Rules?.RuleConnection is not { Count: > 0 } dataProcessingRules)
                continue;
            var layoutSetName = set.Name;
            if (expressions.ConvertedRules.TryGetValue(layoutSetName, out var converted))
                dataProcessingRules = dataProcessingRules.Where(rule => !converted.Contains(rule.Key)).ToDictionary();
            if (expressions.ManualRules.TryGetValue(layoutSetName, out var manual))
            {
                layoutSetsToKeep.Add(layoutSetName);
                messages.Todo(
                    $"Layout set '{layoutSetName}': {manual.Count} calculation(s) conflict with existing expressions. Resolve the conflict before migrating these rules."
                );
                dataProcessingRules = dataProcessingRules.Where(rule => !manual.Contains(rule.Key)).ToDictionary();
            }
            if (dataProcessingRules.Count == 0)
            {
                totalProcessed++;
                continue;
            }

            // Parse JavaScript handler
            if (set.Handler(log.Warning) is not { } jsParser)
            {
                messages.Todo(
                    $"Layout set '{layoutSetName}': RuleHandler.js was not found, so data processing rules "
                        + "could not be converted. Restore the handler or migrate the rules manually."
                );
                layoutSetsToKeep.Add(layoutSetName);
                continue;
            }

            var dataModelInfo = inputs.Model(layoutSetName);
            if (dataModelInfo == null)
            {
                messages.Todo(
                    $"Layout set '{layoutSetName}': the data model could not be resolved, so data processing "
                        + "rules were kept for manual migration."
                );
                layoutSetsToKeep.Add(layoutSetName);
                continue;
            }

            if (collidingProcessorNames.Contains(CSharpCodeGenerator.ProcessorClassName(layoutSetName)))
            {
                messages.Todo(
                    $"Layout set '{layoutSetName}': generated processor name collides with another layout set. Keep its calculation rules for manual conversion."
                );
                layoutSetsToKeep.Add(layoutSetName);
                continue;
            }
            var generator = new CSharpCodeGenerator(
                layoutSetName,
                dataModelInfo,
                dataProcessingRules,
                jsParser,
                inputs.Types(dataModelInfo, log.Warning)
            );
            var generationResult = generator.Generate();

            if (
                !generationResult.Success
                || generationResult.GeneratedCode == null
                || generationResult.ClassName == null
            )
            {
                log.Failed($"Failed to generate data processor for layout set '{layoutSetName}'");
                foreach (var error in generationResult.Errors)
                {
                    log.Failed(error);
                }

                generationFailed = true;
                layoutSetsToKeep.Add(layoutSetName);
                continue;
            }

            // Write the file
            var fileWriter = new DataProcessorFileWriter(projectFolder);
            var (outcome, filePath) = fileWriter.WriteDataProcessor(
                generationResult.ClassName,
                generationResult.GeneratedCode,
                context.Edits
            );
            if (outcome == ProcessorWrite.Conflict)
            {
                layoutSetsToKeep.Add(layoutSetName);
                messages.Todo(
                    $"Kept the existing processor '{filePath}' and the rules for layout set '{layoutSetName}'. "
                        + "Reconcile the rules with the existing implementation before removing the legacy files."
                );
                continue;
            }
            if (outcome == ProcessorWrite.Created)
                log.Ok($"Generated data processor: {filePath}");

            // Register in Program.cs
            var programUpdater = new ProgramCsUpdater(projectFolder);
            if (!programUpdater.RegisterDataProcessor(generationResult.ClassName, context.Edits))
            {
                layoutSetsToKeep.Add(layoutSetName);
                messages.Todo(
                    $"Layout set '{layoutSetName}': register {generationResult.ClassName} as both "
                        + "IDataProcessor and IDataWriteProcessor before the app's existing data processors in Program.cs."
                );
            }

            if (generationResult.FailedConversions > 0)
            {
                messages.Todo(
                    $"Layout set '{layoutSetName}': {generationResult.FailedConversions} of "
                        + $"{generationResult.TotalRules} data processing rule(s) need manual conversion in the generated C# file."
                );
                layoutSetsToKeep.Add(layoutSetName);
            }

            totalProcessed++;
        }

        if (totalProcessed == 0 && !generationFailed && messages.Count == 0)
        {
            log.Skip("No data processing rules found to convert");
        }

        foreach (var message in messages)
            log.Message(message.Status, message.Text);

        return log.Result;
    }
}
