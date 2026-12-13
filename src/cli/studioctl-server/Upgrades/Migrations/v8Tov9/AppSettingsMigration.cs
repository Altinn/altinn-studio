using System.Collections.Frozen;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record SettingChange(string File, SettingFlag? Flag);

internal sealed record SettingChanges(string Key, UpgradeDisposition Disposition, ValueList<SettingChange> Files)
    : UpgradeDetail
{
    internal UpgradeFinding Finding()
    {
        var (id, severity) = Disposition switch
        {
            UpgradeDisposition.Manual => ("remove", UpgradeSeverity.Manual),
            UpgradeDisposition.Advisory => ("review", UpgradeSeverity.Review),
            UpgradeDisposition.Verified => ("removed", UpgradeSeverity.Info),
            _ => throw new ArgumentOutOfRangeException(nameof(Disposition)),
        };
        return UpgradeFinding.Decision(
            $"v9.settings.{Key}.{id}",
            "Settings",
            id,
            severity,
            Disposition,
            [.. Files.Select(file => UpgradeEvidence.InApp(file.File, 0, Key))]
        ) with
        {
            Subject = Key,
            Detail = this,
        };
    }
}

/// <summary>
/// Independent rules on appsettings share a source revision and produce at most one edit per file.
/// Reporting follows rule order and then file name, irrespective of the order of keys in each file.
/// </summary>
internal static class AppSettingsMigration
{
    internal const string HostName = "GeneralSettings:HostName";
    internal const string DataResponse = "FeatureManagement:JsonObjectInDataResponse";
    internal const string EnforceTaskId = "AppSettings:EnforceDataTypeTaskId";

    private sealed record Rule(string Id, string Key)
    {
        internal UpgradeFinding Describe(IGrouping<UpgradeDisposition, (string File, SettingDecision Decision)> group)
        {
            var files = group.Select(match => new SettingChange(
                match.File,
                Key == HostName ? null : match.Decision.Flag
            ));
            return new SettingChanges(Key, group.Key, [.. files]).Finding();
        }

        internal UpgradeDisposition Decide(SettingDecision decision)
        {
            if (!decision.Removed)
                return UpgradeDisposition.Manual;

            // An unknown JsonObjectInDataResponse value needs the same review as false.
            var review = Key switch
            {
                DataResponse => decision.Flag is not { Enabled: true },
                EnforceTaskId => decision.Flag is { Enabled: false },
                _ => false,
            };
            return review ? UpgradeDisposition.Advisory : UpgradeDisposition.Verified;
        }
    }

    private static readonly Rule[] _rules =
    [
        new("settings.hostName", HostName),
        new("settings.dataResponse", DataResponse),
        new("settings.enforceTaskId", EnforceTaskId),
    ];

    private static readonly FrozenSet<string> _keys = _rules
        .Select(rule => rule.Key)
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static async Task<MigrationResult> Plan(string appFolder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var files = new List<(string Path, byte[] Content)>();
        foreach (var path in Directory.EnumerateFiles(Path.GetFullPath(appFolder), AppPaths.AppSettingsFilePattern))
            files.Add((path, await File.ReadAllBytesAsync(path, cancellationToken)));
        return Plan(files, cancellationToken);
    }

    internal static MigrationResult Plan(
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

        List<UpgradePart> steps = [unused.Report()];
        foreach (var rule in _rules)
        {
            var matches = actions.Where(a => a.Decision.Key.Equals(rule.Key, StringComparison.OrdinalIgnoreCase));
            var groups = matches.GroupBy(match => rule.Decide(match.Decision));
            steps.Add(new UpgradePart(rule.Id, groups.Select(rule.Describe)));
        }
        if (unreadable.Count != 0)
            steps.Add(
                new UpgradePart(
                    "settings.unreadable",
                    [
                        UpgradeFinding.Decision(
                            "v9.settings.unreadable",
                            "Settings",
                            "checkFile",
                            UpgradeSeverity.Review,
                            UpgradeDisposition.Advisory,
                            unreadable
                        ),
                    ]
                )
            );
        return MigrationResult.Grouped(steps, edits);
    }
}
