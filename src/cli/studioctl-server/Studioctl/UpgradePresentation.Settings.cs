using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static IEnumerable<UpgradeMessage> SettingsMessages(IReadOnlyList<UpgradeFinding> findings)
    {
        // Keep the public order by file, including when a single key has different outcomes across files.
        if (findings[0].Detail is SettingChanges)
            return findings
                .SelectMany(finding => finding.RequireDetail<SettingChanges>().Files.Select(file => (finding, file)))
                .OrderBy(pair => pair.file.File, StringComparer.Ordinal)
                .Select(pair => SettingMessage(pair.finding, pair.file));

        if (findings[0].Detail is ObsoletePathSettings)
            return ObsoletePathMessages(
                findings
                    .SelectMany(finding => finding.RequireDetail<ObsoletePathSettings>().Settings)
                    .OrderBy(setting => setting.Order)
            );

        var paths = string.Join(", ", findings[0].Evidence.Select(file => file.Path));
        return
        [
            new UpgradeMessage(
                $"Could not check {paths}. Check for invalid UTF-8, duplicate keys or malformed JSON. Save a JSON object in each file and rerun the upgrade.",
                UpgradeMessageStatus.Warning
            ),
        ];
    }

    private static UpgradeMessage SettingMessage(UpgradeFinding finding, SettingChange change)
    {
        var key = finding.Subject;
        var (explanation, whenDisabled) = key switch
        {
            AppSettingsMigration.HostName => ("the platform and studioctl set it", null),
            AppSettingsMigration.DataResponse => (
                "always returns validation issues from the data API as JSON",
                "A client of the obsolete POST .../data?dataType= now gets a list of validation issues instead of a text."
            ),
            AppSettingsMigration.EnforceTaskId => (
                "always refuses changes through the app APIs to a data type's data outside the tasks it is bound to",
                "If the app writes such data in another task, fix a data binding that points at another task's data "
                    + "model, or, if that task writes it on purpose, add the task to the data type's taskIds in "
                    + "applicationmetadata.json."
            ),
            _ => throw new InvalidDataException("Unknown app setting."),
        };

        if (finding.RequiresManualWork)
        {
            var reason = whenDisabled is null ? explanation : $"v9 no longer reads it and {explanation}";
            return new(
                $"Remove {key} from {change.File}: {reason}, but it could not be removed automatically.",
                UpgradeMessageStatus.Todo
            );
        }

        var review = finding.Disposition == UpgradeDisposition.Advisory;
        var show = review || key == AppSettingsMigration.EnforceTaskId;
        var value = show && change.Flag is { } flag ? $" = {flag.Literal}" : "";
        var advice = review ? $" {whenDisabled}" : "";
        var message = whenDisabled is null ? explanation : $"v9 {explanation}";
        return new($"Removed {key}{value} from {change.File}: {message}.{advice}", UpgradeMessageStatus.Warning);
    }

    private static IEnumerable<UpgradeMessage> ObsoletePathMessages(IEnumerable<ObsoletePathSetting> settings)
    {
        yield return new UpgradeMessage(
            "These AppSettings keys are no longer read in v9 and can be deleted: the app files are read from the "
                + "content root of the host in the folder layout Studio creates. A key with a value other than the default "
                + "is marked, since the app's files may then be somewhere v9 does not look. Keys found:",
            UpgradeMessageStatus.Warning
        );
        foreach (var setting in settings)
            yield return new UpgradeMessage(
                setting.Override is null
                    ? $"{setting.File}: {setting.Key}"
                    : $"{setting.File}: {setting.Key} = {setting.Override} "
                        + $"(not the default '{setting.Default}' - check where the app's files are)",
                UpgradeMessageStatus.Warning
            );
    }
}
