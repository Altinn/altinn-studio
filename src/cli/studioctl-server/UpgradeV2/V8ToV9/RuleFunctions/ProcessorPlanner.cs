using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

internal sealed record ProcessorSetInput(
    string LayoutSet,
    AppPath ConfigPath,
    AppPath HandlerPath,
    RuleHandler? Handler,
    string? HandlerError,
    string ModelClassRef,
    DataModelFields? Fields,
    IReadOnlyList<(RuleEntry Entry, V8DataProcessingRule Rule)> Pending
);

internal sealed record ProcessorPlan(
    IReadOnlyList<(AppPath Path, string Source)> CreatedFiles,
    IReadOnlyList<(AppPath ConfigPath, IReadOnlyList<RuleEntry> Entries)> RulesToRemove,
    IReadOnlyList<Finding> Findings,
    ProgramRegistrationUpdater ProgramUpdater
);

/// <summary>
/// Plans C# data processor generation and <c>App/Program.cs</c> registration for data processing rules that did not
/// become calculation expressions: checks generated class-name collisions across layout sets, generates processor
/// source files, compares against any existing processor file, and queues <c>Program.cs</c> registrations.
/// </summary>
internal static class ProcessorPlanner
{
    internal const string GeneratedFolderPrefix =
        AppPaths.App + "/logic/" + DataProcessorGenerator.GeneratedFolder + "/";

    public static AppPath ProcessorPath(string layoutSetName) =>
        AppPath.Parse(GeneratedFolderPrefix + ProcessorClassName(layoutSetName) + ".cs");

    public static string ProcessorClassName(string name)
    {
        var identifier = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (identifier.Length > 0 && char.IsDigit(identifier[0]))
            identifier = "Layout" + identifier;
        return (identifier.Length == 0 ? "Legacy" : char.ToUpperInvariant(identifier[0]) + identifier[1..])
            + "DataProcessor";
    }

    public static ProcessorPlan Plan(
        IReadOnlyList<ProcessorSetInput> sets,
        IReadOnlySet<string> knownLayoutSets,
        IReadOnlyList<CSharpFile> openCode,
        IReadOnlyDictionary<AppPath, CSharpFile> existingCodeByPath
    )
    {
        // A processor file already on disk still owns its class name, even if its original rules are gone.
        var claimedLayoutSets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var set in sets)
        {
            if (set.Pending.Count > 0 || existingCodeByPath.ContainsKey(ProcessorPath(set.LayoutSet)))
                claimedLayoutSets.Add(set.LayoutSet);
        }
        foreach (var layoutSet in knownLayoutSets)
        {
            if (existingCodeByPath.ContainsKey(ProcessorPath(layoutSet)))
                claimedLayoutSets.Add(layoutSet);
        }

        var collisions = claimedLayoutSets
            .GroupBy(ProcessorClassName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .ToDictionary(
                group => group.Key,
                group => group.Order(StringComparer.Ordinal).ToArray(),
                StringComparer.OrdinalIgnoreCase
            );

        existingCodeByPath.TryGetValue(AppPath.Parse(AppPaths.Program), out var programFile);
        var allNames = CSharpNames.Of(openCode.Select(file => file.Root));
        var appNames = CSharpNames.Of(
            openCode
                .Where(file => !file.Path.Value.StartsWith(GeneratedFolderPrefix, StringComparison.Ordinal))
                .Select(file => file.Root)
        );
        var programUpdater = new ProgramRegistrationUpdater(programFile, allNames, appNames);

        var createdFiles = new List<(AppPath Path, string Source)>();
        var rulesToRemove = new List<(AppPath ConfigPath, IReadOnlyList<RuleEntry> Entries)>();
        var findings = new List<Finding>();

        foreach (var set in sets)
        {
            if (set.Pending.Count == 0)
                continue;

            if (set.Handler is null)
            {
                foreach (var (entry, rule) in set.Pending)
                {
                    var at = new Evidence(set.ConfigPath, entry.Range.Start.Line, rule.Id);
                    findings.Add(
                        Finding.Manual(
                            "layouts.processorHandler",
                            $"Layout set '{set.LayoutSet}', rule '{rule.Id}' ({rule.Function}): "
                                + $"{set.HandlerError ?? "RuleHandler.js could not be read"}, so the data "
                                + "processing rule could not be converted.",
                            [at, new Evidence(set.HandlerPath)]
                        )
                    );
                }
                continue;
            }

            var className = ProcessorClassName(set.LayoutSet);
            if (collisions.TryGetValue(className, out var collidingSets))
            {
                var peers = collidingSets.Select(name => new Evidence(AppPath.Parse(AppPaths.Ui + "/" + name)));
                findings.Add(
                    Finding.Manual(
                        "layouts.processorCollision",
                        $"Layout set '{set.LayoutSet}': generated processor name '{className}' collides with "
                            + "another layout set. Keep its data processing rules for manual conversion.",
                        [.. peers]
                    )
                );
                continue;
            }

            var generated = new DataProcessorGenerator(
                set.LayoutSet,
                set.ModelClassRef,
                set.Pending,
                set.Handler,
                set.Fields
            ).Generate();

            foreach (var failed in generated.FailedRules)
            {
                var at = new Evidence(set.ConfigPath, failed.Entry.Range.Start.Line, failed.Rule.Id);
                findings.Add(
                    Finding.Manual(
                        "layouts.processorRules",
                        $"Layout set '{set.LayoutSet}', rule '{failed.Rule.Id}' ({failed.Rule.Function}): "
                            + $"{ProcessorComments.ManualConversion(failed.Problem)} Convert the rule manually "
                            + "and remove it from RuleConfiguration.json.",
                        [at]
                    )
                );
            }

            if (generated.GeneratedCode is not { } generatedCode || generated.ConvertedRules.Count == 0)
                continue;

            var processorPath = ProcessorPath(set.LayoutSet);
            if (existingCodeByPath.TryGetValue(processorPath, out var existingProcessor))
            {
                var existingText = TextContent.From(existingProcessor.Root.ToFullString());
                var same = existingText.Equals(
                    TextContent.From(generatedCode),
                    TextComparisonOptions.IgnoreBomAndLineEndings
                );
                if (!same)
                {
                    findings.Add(
                        Finding.Manual(
                            "layouts.processorConflict",
                            $"Kept the existing processor '{processorPath}' and the rules for layout set "
                                + $"'{set.LayoutSet}'. Reconcile the rules with the existing implementation "
                                + "before removing them.",
                            [new Evidence(processorPath), new Evidence(set.ConfigPath)]
                        )
                    );
                    continue;
                }
                findings.Add(
                    Finding.Changed(
                        "layouts.processorCreated",
                        $"Removed {generated.ConvertedRules.Count} rule(s) from {set.ConfigPath} already "
                            + $"present in {processorPath}.",
                        [new Evidence(set.ConfigPath), new Evidence(processorPath, Symbol: generated.ClassName)]
                    )
                );
            }
            else
            {
                createdFiles.Add((processorPath, generatedCode));
                findings.Add(
                    Finding.Changed(
                        "layouts.processorCreated",
                        $"Generated data processor {processorPath} from {generated.ConvertedRules.Count} rule(s) "
                            + $"in {set.ConfigPath}.",
                        [new Evidence(processorPath, Symbol: generated.ClassName), new Evidence(set.ConfigPath)]
                    )
                );
            }

            if (!programUpdater.TryRegister(generated.ClassName))
            {
                findings.Add(
                    Finding.Manual(
                        "layouts.processorRegistration",
                        $"Layout set '{set.LayoutSet}': register {generated.ClassName} as both "
                            + "IDataProcessor and IDataWriteProcessor before the app's existing data processors "
                            + "in App/Program.cs.",
                        [new Evidence(AppPath.Parse(AppPaths.Program)), new Evidence(processorPath)]
                    )
                );
            }

            rulesToRemove.Add((set.ConfigPath, [.. generated.ConvertedRules]));
        }

        return new ProcessorPlan(createdFiles, rulesToRemove, findings, programUpdater);
    }
}
