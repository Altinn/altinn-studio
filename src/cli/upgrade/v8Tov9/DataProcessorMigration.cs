using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class DataProcessorMigration
{
    internal static MigrationResult Convert(MigrationContext context, HashSet<string> layoutSetsToKeep)
    {
        var projectFolder = context.Root;
        var log = new MigrationLog();
        var uiPath = Path.Combine(projectFolder, "App", "ui");
        if (!Directory.Exists(uiPath))
        {
            uiPath = Path.Combine(projectFolder, "ui");
            if (!Directory.Exists(uiPath))
            {
                log.Skip("No UI directory found, skipping data processor generation");
                return log.Result;
            }
        }

        var expressions = CalculationMigration.Migrate(projectFolder, context.Edits, log.Warning);
        var expressionCount = expressions.ConvertedRules.Values.Sum(rules => rules.Count);
        if (expressionCount > 0)
            log.Ok($"Converted {expressionCount} calculation(s) to data model expressions");
        foreach (var reason in expressions.FallbackReasons)
            log.Info($"[Expression conversion skipped] {reason}");

        var layoutSetDirectories = Directory.GetDirectories(uiPath).Order(StringComparer.Ordinal).ToArray();
        var collidingProcessorNames = layoutSetDirectories
            .Where(directory =>
            {
                var layout = Path.GetFileName(directory);
                var existingProcessor = File.Exists(
                    Path.Combine(
                        projectFolder,
                        "App",
                        "logic",
                        "ConvertedLegacyRules",
                        CSharpCodeGenerator.ProcessorClassName(layout) + ".cs"
                    )
                );
                var configPath = Path.Combine(directory, "RuleConfiguration.json");
                if (!File.Exists(configPath))
                    return existingProcessor;
                var config = new RuleConfigurationParser(configPath);
                config.Parse();
                expressions.ConvertedRules.TryGetValue(layout, out var converted);
                expressions.ManualRules.TryGetValue(layout, out var manual);
                return config
                        .GetDataProcessingRules()
                        .Keys.Any(id => converted?.Contains(id) != true && manual?.Contains(id) != true)
                    || existingProcessor;
            })
            .GroupBy(
                directory => CSharpCodeGenerator.ProcessorClassName(Path.GetFileName(directory)),
                StringComparer.OrdinalIgnoreCase
            )
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var totalProcessed = 0;
        var generationFailed = false;
        var messages = new List<UpgradeMessage>();

        foreach (var layoutSetPath in layoutSetDirectories)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var layoutSetName = Path.GetFileName(layoutSetPath);
            var ruleConfigPath = Path.Combine(layoutSetPath, "RuleConfiguration.json");

            if (!File.Exists(ruleConfigPath))
            {
                continue;
            }

            // Parse rule configuration
            var configParser = new RuleConfigurationParser(ruleConfigPath);
            configParser.Parse();
            var dataProcessingRules = configParser.GetDataProcessingRules();

            if (dataProcessingRules.Count == 0)
            {
                continue;
            }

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
            var ruleHandlerPath = Path.Combine(layoutSetPath, "RuleHandler.js");
            if (!File.Exists(ruleHandlerPath))
            {
                messages.Todo(
                    $"Layout set '{layoutSetName}': RuleHandler.js was not found, so data processing rules "
                        + "could not be converted. Restore the handler or migrate the rules manually."
                );
                layoutSetsToKeep.Add(layoutSetName);
                continue;
            }

            var jsParser = new RuleHandlerParser(ruleHandlerPath, log.Warning);
            jsParser.Parse();

            // Resolve data model
            var dataModelResolver = new DataModelResolver(projectFolder);
            dataModelResolver.LoadConfiguration();
            var dataModelInfo = dataModelResolver.GetDataModelInfo(layoutSetName);

            if (dataModelInfo == null)
            {
                messages.Todo(
                    $"Layout set '{layoutSetName}': the data model could not be resolved, so data processing "
                        + "rules were kept for manual migration."
                );
                layoutSetsToKeep.Add(layoutSetName);
                continue;
            }

            // Initialize type resolver
            var typeResolver = new DataModelTypeResolver(projectFolder, log.Warning);
            var typeResolverLoaded = typeResolver.LoadDataModelType(dataModelInfo);

            // Generate C# code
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
                typeResolverLoaded ? typeResolver : null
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
