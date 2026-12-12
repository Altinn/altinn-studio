using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string CalculationText(UpgradeFinding finding)
    {
        var set = finding.Subject;
        return (finding.Code, finding.Detail) switch
        {
            ("v9.rules.unreadable", _) =>
                "Fix malformed or duplicate entries in RuleConfiguration.json and rerun the upgrade. All calculation sources were kept.",
            ("layouts.expressionConversions", ConvertedCalculations converted) =>
                $"Converted {converted.Layouts.Sum(layout => layout.RuleIds.Count)} calculation(s) to data model expressions",
            ("layouts.expressionFallback", CalculationFallback fallback) =>
                $"[Expression conversion skipped] Layout set '{set}', calculation '{fallback.Function}' ({fallback.RuleId}): {CalculationProblemText(fallback.Problem)}",
            ("layouts.expressionConflicts", CalculationRules conflicts) =>
                $"Layout set '{set}': {conflicts.RuleIds.Count} calculation(s) conflict with existing expressions. Resolve the conflict before migrating these rules.",
            ("layouts.processorHandler", _) =>
                $"Layout set '{set}': RuleHandler.js was not found, so data processing rules "
                    + "could not be converted. Restore the handler or migrate the rules manually.",
            ("layouts.processorModel", _) =>
                $"Layout set '{set}': the data model could not be resolved, so data processing "
                    + "rules were kept for manual migration.",
            ("layouts.processorCollision", _) =>
                $"Layout set '{set}': generated processor name collides with another layout set. Keep its calculation rules for manual conversion.",
            ("layouts.processorConflict", _) =>
                $"Kept the existing processor '{CheckoutFile(null, finding.Evidence[0].Path)}' and the rules for layout set '{set}'. "
                    + "Reconcile the rules with the existing implementation before removing the legacy files.",
            ("layouts.processorCreated", _) =>
                $"Generated data processor: {CheckoutFile(null, finding.Evidence[0].Path)}",
            ("layouts.processorsRegistered", _) =>
                $"  Registered {string.Join(", ", finding.Evidence.Select(site => site.Symbol))} in {Path.GetFileName(finding.Subject)}",
            ("layouts.processorRegistration", ProcessorClass processor) =>
                $"Layout set '{set}': register {processor.ClassName} as both "
                    + "IDataProcessor and IDataWriteProcessor before the app's existing data processors in Program.cs.",
            ("layouts.processorRules", PendingProcessorRules pending) =>
                $"Layout set '{set}': {pending.Rules.Count} of {pending.Total} data processing rule(s) need manual conversion in the generated C# file.",
            ("layouts.processorNone", _) => "No data processing rules found to convert",
            _ => throw new InvalidDataException($"Missing calculation presentation for {finding.Code}."),
        };
    }
}
