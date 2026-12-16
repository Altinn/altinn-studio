using System.Collections.Frozen;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Independent rules on appsettings share a source revision and produce at most one edit per file.
/// Reporting follows rule order and then file name, irrespective of the order of keys in each file.
/// </summary>
internal static class AppSettingsMigration
{
    internal const string HostName = "GeneralSettings:HostName";
    internal const string DataResponse = "FeatureManagement:JsonObjectInDataResponse";
    internal const string EnforceTaskId = "AppSettings:EnforceDataTypeTaskId";

    private sealed record Rule(string Key, string Explanation, string? WhenDisabled)
    {
        internal UpgradeFinding Describe(string file, SettingDecision decision)
        {
            var evidence = UpgradeEvidence.InApp(file, 0, Key);

            // An unknown JsonObjectInDataResponse value needs the same review as false.
            var review = Key switch
            {
                DataResponse => decision.Flag is not { Enabled: true },
                EnforceTaskId => decision.Flag is { Enabled: false },
                _ => false,
            };
            var advice = review ? $" {WhenDisabled}" : "";
            if (!decision.Removed)
            {
                // A leftover key changes nothing: v9 ignores it, or reads HostName as v8 did.
                var reason = WhenDisabled is null ? Explanation : $"v9 no longer reads it and {Explanation}";
                return UpgradeFinding.Warning(
                    "settings.remove",
                    $"Remove {Key} from {file}: {reason}, but it could not be removed automatically.{advice}",
                    [evidence]
                );
            }

            var flag = Key == HostName ? null : decision.Flag;
            var show = review || Key == EnforceTaskId;
            var value = show && flag is { } f ? $" = {f.Literal}" : "";
            var message = WhenDisabled is null ? Explanation : $"v9 {Explanation}";
            var text = $"Removed {Key}{value} from {file}: {message}.{advice}";
            return UpgradeFinding.Warning(review ? "settings.review" : "settings.removed", text, [evidence]);
        }
    }

    private static readonly Rule[] _rules =
    [
        new(HostName, "the platform and studioctl set it", null),
        new(
            DataResponse,
            "always returns validation issues from the data API as JSON",
            "A client of the obsolete POST .../data?dataType= now gets a list of validation issues instead of a text."
        ),
        new(
            EnforceTaskId,
            "always refuses changes through the app APIs to a data type's data outside the tasks it is bound to",
            "If the app writes such data in another task, fix a data binding that points at another task's data "
                + "model, or, if that task writes it on purpose, add the task to the data type's taskIds in "
                + "applicationmetadata.json."
        ),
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
        var edits = new List<WorkspaceEdit>();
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
                edits.Add(WorkspaceEdit.Replace(path, content, edit.Replacement));
            foreach (var decision in edit.Decisions)
                actions.Add((file, decision));
        }

        var findings = new List<UpgradeFinding>(unused.Report());
        foreach (var rule in _rules)
        {
            // Keep order by rule then file name, including when a single key has different outcomes across files.
            findings.AddRange(
                actions
                    .Where(a => a.Decision.Key.Equals(rule.Key, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(match => match.File, StringComparer.Ordinal)
                    .Select(match => rule.Describe(match.File, match.Decision))
            );
        }
        if (unreadable.Count != 0)
        {
            var paths = string.Join(", ", unreadable.Select(file => file.Path));
            findings.Add(
                UpgradeFinding.Warning(
                    "settings.unreadable",
                    $"Could not check {paths}. Check for invalid UTF-8, duplicate keys or malformed JSON. Save a JSON object in each file and rerun the upgrade.",
                    unreadable
                )
            );
        }
        return new MigrationResult(findings, edits);
    }
}
