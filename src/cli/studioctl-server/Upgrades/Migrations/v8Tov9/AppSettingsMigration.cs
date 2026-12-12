using System.Collections.Frozen;
using System.Collections.Immutable;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

internal sealed record SettingsStep(string Name, MigrationResult Result, string Unchanged = "")
{
    internal UpgradeStep AsStep() =>
        Result.Messages.Count > 0
            ? new UpgradeStep(Name, Result.Messages)
            : new UpgradeStep(Name, [new UpgradeMessage(Unchanged, UpgradeMessageStatus.Skip)]) { IsUnchanged = true };
}

internal sealed record SettingsPlan(IReadOnlyList<DocumentEdit> Edits, IReadOnlyList<SettingsStep> Steps)
{
    internal MigrationResult AsResult() =>
        new(
            [.. Steps.SelectMany(step => step.Result.Messages)],
            findings: [.. Steps.SelectMany(step => step.Result.Findings)],
            edits: Edits
        )
        {
            Parts = Steps.Select(step => step.AsStep()).ToImmutableArray(),
        };
}

/// <summary>
/// Independent rules on appsettings share a source revision and produce at most one edit per file.
/// Reporting follows rule order and then file name, irrespective of the order of keys in each file.
/// </summary>
internal static class AppSettingsMigration
{
    private enum SettingAction
    {
        Removed,
        Review,
        RemoveManually,
    }

    private sealed record Rule(
        string Key,
        string Name,
        string Unchanged,
        string Explanation,
        string? WhenDisabled = null,
        bool ReviewUnknownValue = false,
        bool ShowEnabledValue = false
    )
    {
        internal string Reason => WhenDisabled is null ? Explanation : $"v9 {Explanation}";

        internal UpgradeMessage Message(string file, SettingFlag? flag, SettingAction action)
        {
            if (action == SettingAction.RemoveManually)
            {
                var reason = WhenDisabled is null ? Explanation : $"v9 no longer reads it and {Explanation}";
                return new(
                    $"Remove {Key} from {file}: {reason}, but it could not be removed automatically.",
                    UpgradeMessageStatus.Todo
                );
            }

            // Keep only recognized feature flag literals. Host names and unrecognized
            // settings can contain private values and are never echoed to the CLI.
            var showValue = action == SettingAction.Review || ShowEnabledValue;
            var value = showValue && flag is { } setting ? $" = {setting.Literal}" : "";
            var advice = action == SettingAction.Review ? $" {WhenDisabled}" : "";
            return new($"Removed {Key}{value} from {file}: {Reason}.{advice}", UpgradeMessageStatus.Warning);
        }

        internal SettingAction Decide(SettingDecision decision)
        {
            if (!decision.Removed)
                return SettingAction.RemoveManually;
            var disabled = decision.Flag is { } flag ? !flag.Enabled : ReviewUnknownValue;
            return disabled && WhenDisabled is not null ? SettingAction.Review : SettingAction.Removed;
        }
    }

    private static readonly Rule[] _rules =
    [
        new(
            "GeneralSettings:HostName",
            "GeneralSettings host name",
            "No GeneralSettings:HostName in the appsettings files",
            "the platform and studioctl set it"
        ),
        new(
            "FeatureManagement:JsonObjectInDataResponse",
            "JsonObjectInDataResponse feature flag",
            "No JsonObjectInDataResponse feature flag in the appsettings files",
            "always returns validation issues from the data API as JSON",
            "A client of the obsolete POST .../data?dataType= now gets a list of validation issues instead of a text.",
            ReviewUnknownValue: true
        ),
        new(
            "AppSettings:EnforceDataTypeTaskId",
            "EnforceDataTypeTaskId setting",
            "No AppSettings:EnforceDataTypeTaskId in the appsettings files",
            "always refuses changes through the app APIs to a data type's data outside the tasks it is bound to",
            "If the app writes such data in another task, fix a data binding that points at another task's data "
                + "model, or, if that task writes it on purpose, add the task to the data type's taskIds in "
                + "applicationmetadata.json.",
            ShowEnabledValue: true
        ),
    ];

    private static readonly FrozenSet<string> _keys = _rules
        .Select(rule => rule.Key)
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static async Task<SettingsPlan> Plan(string appFolder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var files = new List<(string Path, byte[] Content)>();
        foreach (var path in Directory.EnumerateFiles(Path.GetFullPath(appFolder), AppPaths.AppSettingsFilePattern))
            files.Add((path, await File.ReadAllBytesAsync(path, cancellationToken)));
        return Plan(files, cancellationToken);
    }

    internal static SettingsPlan Plan(
        IEnumerable<(string Path, byte[] Content)> files,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var edits = new List<DocumentEdit>();
        var actions = new List<(string File, SettingDecision Decision)>();
        var unused = new AppSettingsRemovedKeysDetector();
        var unreadable = new List<UpgradeEvidence>();
        foreach (var (path, content) in files.OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = Path.GetFileName(path);
            if (AppSettingsDocument.Read(content) is not { } document)
            {
                unreadable.Add(UpgradeEvidence.InApp(file, 0, ""));
                continue;
            }

            unused.Inspect(file, document);
            var edit = document.Remove(_keys);
            if (edit.Replacement is not null)
                edits.Add(new DocumentEdit(path, content, edit.Replacement));
            foreach (var decision in edit.Decisions)
                actions.Add((file, decision));
        }

        List<SettingsStep> steps = [unused.Report()];
        foreach (var rule in _rules)
        {
            var matches = actions.Where(a => a.Decision.Key.Equals(rule.Key, StringComparison.OrdinalIgnoreCase));
            steps.Add(Describe(rule, matches));
        }
        if (unreadable.Count != 0)
            steps.Add(UncheckedFiles(unreadable));
        return new SettingsPlan(edits, steps);
    }

    private static SettingsStep UncheckedFiles(List<UpgradeEvidence> files)
    {
        const string guidance =
            "Check for invalid UTF-8, duplicate keys or malformed JSON. Save a JSON object in each file and rerun the upgrade.";
        var result = new MigrationResult(
            [
                new(
                    $"Could not check {string.Join(", ", files.Select(file => file.Path))}. {guidance}",
                    UpgradeMessageStatus.Warning
                ),
            ],
            findings:
            [
                new UpgradeFinding(
                    "v9.settings.unreadable",
                    "Settings",
                    "checkFile",
                    "",
                    UpgradeSeverity.Review,
                    "Some settings files could not be checked",
                    guidance,
                    files
                ),
            ]
        );
        return new SettingsStep("Unchecked settings", result);
    }

    private static SettingsStep Describe(Rule rule, IEnumerable<(string File, SettingDecision Decision)> matches)
    {
        var messages = new List<UpgradeMessage>();
        var groups = new Dictionary<SettingAction, List<UpgradeEvidence>>();
        foreach (var (file, decision) in matches)
        {
            var action = rule.Decide(decision);
            messages.Add(rule.Message(file, decision.Flag, action));
            if (!groups.TryGetValue(action, out var evidence))
                groups[action] = evidence = [];
            evidence.Add(UpgradeEvidence.InApp(file, 0, rule.Key));
        }

        var result = new MigrationResult(
            messages,
            findings: [.. groups.Select(group => DescribeAction(rule, group.Key, group.Value))]
        );
        return new SettingsStep(rule.Name, result, rule.Unchanged);
    }

    private static UpgradeFinding DescribeAction(
        Rule rule,
        SettingAction action,
        IReadOnlyList<UpgradeEvidence> evidence
    )
    {
        var (id, severity, title) = action switch
        {
            SettingAction.RemoveManually => ("remove", UpgradeSeverity.Manual, $"Remove {rule.Key} manually"),
            SettingAction.Review => ("review", UpgradeSeverity.Review, $"Check behavior after removing {rule.Key}"),
            SettingAction.Removed => ("removed", UpgradeSeverity.Info, $"Removed {rule.Key}"),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        return new UpgradeFinding(
            $"v9.settings.{rule.Key}.{id}",
            "Settings",
            id,
            rule.Key,
            severity,
            title,
            action == SettingAction.Review ? $"{rule.Reason}. {rule.WhenDisabled}" : $"{rule.Reason}.",
            evidence
        );
    }
}
