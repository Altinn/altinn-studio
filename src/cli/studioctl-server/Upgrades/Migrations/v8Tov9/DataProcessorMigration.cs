using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal static class DataProcessorMigration
{
    internal static MigrationResult Convert(
        MigrationContext context,
        LegacyRuleInputs inputs,
        HashSet<string> layoutSetsToKeep
    )
    {
        // Calculations across different layout sets can write the same model field. Until all
        // inputs can be inspected, preserve the entire set and defer processor generation.
        var unreadable = inputs.Sets.Where(set => set.Rules is null).Select(set => set.Configuration).ToArray();
        if (unreadable.Length > 0)
        {
            layoutSetsToKeep.UnionWith(inputs.Sets.Select(set => set.Name));
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Decision(
                        "v9.rules.unreadable",
                        "Layouts",
                        "repairConfiguration",
                        UpgradeSeverity.Manual,
                        UpgradeDisposition.Manual,
                        unreadable
                    ),
                ]
            );
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        if (!inputs.Sets.Any(set => set.Rules?.RuleConnection is { Count: > 0 }))
            return new MigrationResult(findings: [UpgradeFinding.Skip("layouts.processorNone")]);

        var builder = new MigrationResultBuilder();
        var expressions = CalculationMigration.Plan(inputs, builder.Findings.Add);
        builder.Edits.AddRange(expressions.Edits);
        var plans = inputs.Sets.Select(set => ProcessorPlan.Create(set, expressions)).ToArray();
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
        foreach (var plan in plans)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var set = plan.Set;
            if (set.Rules?.RuleConnection is not { Count: > 0 })
                continue;
            var first = followUps.Count;
            if (plan.Manual.Count > 0)
                followUps.Add(
                    UpgradeFinding.Manual(
                        "layouts.expressionConflicts",
                        new CalculationRules(plan.Manual),
                        set.Name,
                        [set.Configuration]
                    )
                );
            if (plan.Pending.Count > 0)
            {
                collisions.TryGetValue(plan.ClassName, out var peers);
                GenerateProcessor(program, inputs, plan, peers, builder, followUps);
            }
            if (followUps.Skip(first).Any(finding => finding.RequiresManualWork))
                layoutSetsToKeep.Add(set.Name);
        }

        if (program.PlanEdit() is { } registration)
        {
            builder.Edits.Add(registration.Edit);
            var path = UpgradeEvidence.Relative(context.Root, registration.Edit.Path);
            builder.Findings.Add(
                UpgradeFinding.Info(
                    "layouts.processorsRegistered",
                    subject: path,
                    evidence: [.. registration.Classes.Select(name => UpgradeEvidence.File(path, symbol: name))]
                )
            );
        }
        builder.Findings.AddRange(followUps);
        return builder.Build();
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
                    new ConvertedCalculations([
                        .. converted.Select(plan => new LayoutCalculations(plan.Set.Name, plan.Converted)),
                    ]),
                    evidence: [.. converted.Select(plan => plan.Set.Configuration)]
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
                    fallback,
                    fallback.LayoutSet,
                    fallback.Problem is CalculationProblem.MissingSchema schema
                        ? [source, UpgradeEvidence.File(schema.Path)]
                        : [source]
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
                    subject: set.Name,
                    evidence: [set.Configuration, set.HandlerFile]
                )
            );
            return;
        }
        if (inputs.Model(set.Name) is not { } model)
        {
            followUps.Add(
                UpgradeFinding.Manual("layouts.processorModel", subject: set.Name, evidence: [set.Configuration])
            );
            return;
        }
        if (collisions is not null)
        {
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorCollision",
                    new ProcessorCollision(plan.ClassName, [.. collisions.Select(other => other.Name)]),
                    set.Name,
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
        if (outcome == ProcessorWrite.Conflict)
        {
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorConflict",
                    new ProcessorClass(generated.ClassName),
                    set.Name,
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
                    new ProcessorClass(generated.ClassName),
                    set.Name,
                    [processor]
                )
            );
        }

        if (!program.TryRegister(generated.ClassName))
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorRegistration",
                    new ProcessorClass(generated.ClassName),
                    set.Name,
                    [UpgradeEvidence.File(AppPaths.Program), processor]
                )
            );

        if (generated.FailedRules.Count > 0)
            followUps.Add(
                UpgradeFinding.Manual(
                    "layouts.processorRules",
                    new PendingProcessorRules(generated.TotalRules, generated.FailedRules),
                    set.Name,
                    [processor, set.Configuration]
                )
            );
    }

    // Resolve ownership only once. A rule is either an expression, a conflict requiring manual
    // work or a candidate for C# generation. The same partition drives collision checks and edits.
    private sealed record ProcessorPlan(
        LegacyRuleSet Set,
        string ClassName,
        ValueList<string> Converted,
        ValueList<string> Manual,
        Dictionary<string, DataProcessingRule> Pending
    )
    {
        public static ProcessorPlan Create(LegacyRuleSet set, CalculationMigrationResult expressions)
        {
            expressions.ConvertedRules.TryGetValue(set.Name, out var converted);
            expressions.ManualRules.TryGetValue(set.Name, out var manual);
            var pending = (set.Rules?.RuleConnection ?? [])
                .Where(rule => converted?.Contains(rule.Key) != true && manual?.Contains(rule.Key) != true)
                .ToDictionary();
            return new ProcessorPlan(
                set,
                CSharpCodeGenerator.ProcessorClassName(set.Name),
                converted is null ? [] : [.. converted.Order(StringComparer.Ordinal)],
                manual is null ? [] : [.. manual.Order(StringComparer.Ordinal)],
                pending
            );
        }
    }
}

internal sealed record CalculationRules(ValueList<string> RuleIds) : UpgradeDetail;

internal sealed record LayoutCalculations(string LayoutSet, ValueList<string> RuleIds);

internal sealed record ConvertedCalculations(ValueList<LayoutCalculations> Layouts) : UpgradeDetail;

internal sealed record ProcessorClass(string ClassName) : UpgradeDetail;

internal sealed record ProcessorCollision(string ClassName, ValueList<string> LayoutSets) : UpgradeDetail;

internal sealed record PendingProcessorRules(int Total, ValueList<FailedRuleInfo> Rules) : UpgradeDetail;
