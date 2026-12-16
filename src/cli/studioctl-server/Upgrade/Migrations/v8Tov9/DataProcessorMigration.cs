using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class DataProcessorMigration
{
    internal static (MigrationResult Proposal, ValueList<string> RetainedSets) Convert(
        MigrationContext context,
        LegacyRuleInputs inputs,
        CSharpSourceScanner? scanner = null
    )
    {
        // Calculations across different layout sets can write the same model field. Until all
        // inputs can be inspected, preserve the entire set and defer processor generation.
        var unreadable = inputs.Sets.Where(set => set.Rules is null).Select(set => set.Configuration).ToArray();
        if (unreadable.Length > 0)
        {
            var problem = UpgradeFinding.Manual(
                "layouts.unreadableRules",
                "Fix malformed or duplicate entries in RuleConfiguration.json and rerun the upgrade. All calculation sources were kept.",
                unreadable
            );
            return (new MigrationResult([problem]), [.. inputs.Sets.Select(set => set.Name)]);
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        if (!inputs.Sets.Any(set => set.Rules?.RuleConnection is { Count: > 0 }))
            return (
                new MigrationResult([
                    UpgradeFinding.Skip("layouts.processorNone", "No data processing rules found to convert"),
                ]),
                []
            );

        var builder = new MigrationResultBuilder();
        var expressions = CalculationMigration.Plan(inputs, builder.Findings.Add);
        builder.Edits.AddRange(expressions.Edits);
        var plans = inputs.Sets.Select(set => ProcessorPlan.Create(set, expressions, builder.Findings.Add)).ToArray();
        ReportExpressions(expressions, plans, builder);

        // A processor already on disk still owns its name, even if the original rules are gone.
        var collisions = plans
            .Where(plan =>
                plan.Pending.Count > 0 || File.Exists(DataProcessorFile.FilePath(context.Root, plan.ClassName))
            )
            .GroupBy(plan => plan.ClassName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .ToDictionary(
                group => group.Key,
                group => group.Select(plan => plan.Set).ToArray(),
                StringComparer.OrdinalIgnoreCase
            );

        var program = new ProgramCsUpdater(context.Root);
        var followUps = new List<UpgradeFinding>();
        var retained = new List<string>();
        foreach (var plan in plans)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var set = plan.Set;
            if (set.Rules?.RuleConnection is not { Count: > 0 })
                continue;
            var first = followUps.Count;
            foreach (var (id, reason) in plan.NeverApplied)
                followUps.Add(
                    UpgradeFinding.Warning(
                        "layouts.processorDropped",
                        $"Layout set '{set.Name}': dropped data processing rule '{id}' because {reason}, so v8 never applied it.",
                        [set.Configuration]
                    )
                );
            if (plan.Manual.Count > 0)
                followUps.Add(
                    UpgradeFinding.Manual(
                        "layouts.expressionConflicts",
                        $"Layout set '{set.Name}': {plan.Manual.Count} calculation(s) conflict with existing expressions. Resolve the conflict before migrating these rules.",
                        [set.Configuration]
                    )
                );
            if (plan.Pending.Count > 0)
            {
                collisions.TryGetValue(plan.ClassName, out var peers);
                GenerateProcessor(program, inputs, plan, peers, builder, followUps);
            }
            if (followUps.Skip(first).Any(finding => finding.RequiresManualWork))
                retained.Add(set.Name);
        }

        if (program.PlanEdit() is { } registration)
        {
            builder.Edits.Add(registration.Edit);
            scanner?.SyncExternalEdit(registration.Edit.Path, registration.Root, registration.Edit.Proposed);
            var path = UpgradeEvidence.Relative(context.Root, registration.Edit.Path);
            builder.Findings.Add(
                UpgradeFinding.Info(
                    "layouts.processorsRegistered",
                    $"  Registered {string.Join(", ", registration.Classes)} in {Path.GetFileName(path)}",
                    [.. registration.Classes.Select(name => UpgradeEvidence.File(path, symbol: name))]
                )
            );
        }
        builder.Findings.AddRange(followUps);
        return (builder.Build(), [.. retained]);
    }

    private static void ReportExpressions(
        CalculationMigrationResult expressions,
        ProcessorPlan[] plans,
        MigrationResultBuilder builder
    )
    {
        var converted = plans.Where(plan => plan.Converted.Count > 0).ToArray();
        if (converted.Length > 0)
            builder.Findings.Add(
                UpgradeFinding.Checked(
                    "layouts.expressionConversions",
                    $"Converted {converted.Sum(plan => plan.Converted.Count)} calculation(s) to data model expressions",
                    [.. converted.Select(plan => plan.Set.Configuration)]
                )
            );

        if (expressions.Fallbacks.Count == 0)
            return;
        var sources = plans.ToDictionary(plan => plan.Set.Name, plan => plan.Set.Configuration, StringComparer.Ordinal);
        foreach (var fallback in expressions.Fallbacks)
        {
            var source = sources[fallback.LayoutSet];
            builder.Findings.Add(
                UpgradeFinding.Info(
                    "layouts.expressionFallback",
                    $"[Expression conversion skipped] Layout set '{fallback.LayoutSet}', calculation '{fallback.Function}' ({fallback.RuleId}): {fallback.Message}",
                    fallback.SchemaPath is { } schemaPath ? [source, UpgradeEvidence.File(schemaPath)] : [source]
                )
            );
        }
    }

    private static void GenerateProcessor(
        ProgramCsUpdater program,
        LegacyRuleInputs inputs,
        ProcessorPlan plan,
        LegacyRuleSet[]? collisions,
        MigrationResultBuilder builder,
        List<UpgradeFinding> followUps
    )
    {
        var set = plan.Set;
        if (set.Handler(builder.Findings.Add) is not { } handler)
        {
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorHandler",
                    $"Layout set '{set.Name}': RuleHandler.js was not found, so data processing rules "
                        + "could not be converted. Restore the handler or migrate the rules manually.",
                    [set.Configuration, set.HandlerFile]
                )
            );
            return;
        }
        if (inputs.Model(set.Name) is not { } model)
        {
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorModel",
                    $"Layout set '{set.Name}': the data model could not be resolved, so data processing "
                        + "rules were kept for manual migration.",
                    [set.Configuration]
                )
            );
            return;
        }
        if (collisions is not null)
        {
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorCollision",
                    $"Layout set '{set.Name}': generated processor name collides with another layout set. Keep its calculation rules for manual conversion.",
                    [.. collisions.Select(other => UpgradeEvidence.File(other.RelativeFolder))]
                )
            );
            return;
        }

        var generated = new CSharpCodeGenerator(
            set.Name,
            model,
            plan.Pending,
            handler,
            inputs.Types(model, builder.Findings.Add)
        ).Generate();
        var (outcome, path, creation) = new DataProcessorFile(inputs.Root).Plan(
            generated.ClassName,
            generated.GeneratedCode
        );
        var processor = UpgradeEvidence.File(path);
        var displayPath = path.Replace('/', Path.DirectorySeparatorChar);
        if (outcome == ProcessorWrite.Conflict)
        {
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorConflict",
                    $"Kept the existing processor '{displayPath}' and the rules for layout set '{set.Name}'. "
                        + "Reconcile the rules with the existing implementation before removing the legacy files.",
                    [processor, set.Configuration]
                )
            );
            return;
        }
        if (creation is not null)
        {
            builder.Edits.Add(creation);
            builder.Findings.Add(
                UpgradeFinding.Changed(
                    "layouts.processorCreated",
                    $"Generated data processor: {displayPath}",
                    [processor]
                )
            );
        }

        if (!program.TryRegister(generated.ClassName))
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorRegistration",
                    $"Layout set '{set.Name}': register {generated.ClassName} as both "
                        + "IDataProcessor and IDataWriteProcessor before the app's existing data processors in Program.cs.",
                    [UpgradeEvidence.File(AppPaths.Program), processor]
                )
            );

        if (generated.FailedRules.Count > 0)
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorRules",
                    $"Layout set '{set.Name}': {generated.FailedRules.Count} of {generated.TotalRules} data processing rule(s) need manual conversion in the generated C# file.",
                    [processor, set.Configuration]
                )
            );
    }

    // Resolve ownership only once. A rule is either dropped, an expression, a conflict requiring manual
    // work or a candidate for C# generation. The same partition drives collision checks and edits.
    private sealed record ProcessorPlan(
        LegacyRuleSet Set,
        string ClassName,
        IReadOnlyDictionary<string, string> NeverApplied,
        ValueList<string> Converted,
        ValueList<string> Manual,
        Dictionary<string, DataProcessingRule> Pending
    )
    {
        public static ProcessorPlan Create(
            LegacyRuleSet set,
            CalculationMigrationResult expressions,
            Action<UpgradeFinding> warn
        )
        {
            var neverApplied = set.NeverAppliedDataRules(warn);
            expressions.ConvertedRules.TryGetValue(set.Name, out var converted);
            expressions.ManualRules.TryGetValue(set.Name, out var manual);
            var pending = (set.Rules?.RuleConnection ?? [])
                .Where(rule =>
                    !neverApplied.ContainsKey(rule.Key)
                    && converted?.Contains(rule.Key) != true
                    && manual?.Contains(rule.Key) != true
                )
                .ToDictionary();
            return new ProcessorPlan(
                set,
                CSharpCodeGenerator.ProcessorClassName(set.Name),
                neverApplied,
                converted is null ? [] : [.. converted.Order(StringComparer.Ordinal)],
                manual is null ? [] : [.. manual.Order(StringComparer.Ordinal)],
                pending
            );
        }
    }
}
