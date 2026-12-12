using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static IEnumerable<UpgradeMessage> AppDocumentMessages(UpgradeFinding finding, string? root)
    {
        if (finding.Detail is HiddenData hidden)
        {
            yield return HiddenDataMessage(finding, hidden);
            yield break;
        }
        if (finding.Code == "validation.addedInvalid")
        {
            foreach (var site in finding.Evidence)
            {
                yield return new UpgradeMessage(
                    $"Added Invalid to explicit Schema validation lists in {CheckoutFile(root, site.Path)}",
                    Status(finding)
                );
            }
            yield break;
        }

        string FileName() => CheckoutFile(root, finding.Evidence.Single().Path);
        var text = finding.Code switch
        {
            "schema.noVersion" =>
                "Kept schema references: no Altinn.App package version was set in this run. Point any $schema still "
                    + "on altinncdn.no at https://altinn.studio/designer/app-dist/<version>/schemas/json/... manually.",
            "schema.current" => "No altinncdn.no schema references to update",
            "schema.updated" when finding.Detail is SchemaLocation updated =>
                $"Updated {finding.Evidence.Count} schema reference(s) to {SchemaRefMigration.AppDistUrl(updated.Version)}",
            "schema.unreadable" when finding.Detail is SchemaReadFailure failure =>
                $"Could not read {AppPaths.ProjectRelative(finding.Subject)} ({failure.Diagnostic}); left its $schema unchanged.",
            "schema.unpublished" when finding.Detail is SchemaLocation schema =>
                $"Left $schema {schema.Url} unchanged in {AppPaths.ProjectRelative(finding.Subject)}: app-dist {schema.Version} does not publish it.",
            "launch.updated" => "Launch settings migrated",
            "launch.current" => "Launch settings already up to date",
            "launch.notObject" => $"{FileName()} does not contain a JSON object. Writing standard launch settings.",
            "launch.invalidJson" => $"Could not parse {FileName()}. Writing standard launch settings.",
            "validation.noUi" => "No UI directory found",
            "validation.masksCurrent" => "No Schema validation lists require Invalid",
            _ => Fallback(finding),
        };
        yield return new UpgradeMessage(text, Status(finding));
    }

    private static UpgradeMessage HiddenDataMessage(UpgradeFinding finding, HiddenData data)
    {
        static string Describe(HiddenField item)
        {
            var file = item.File.Replace('/', Path.DirectorySeparatorChar);
            return item.Kind switch
            {
                HiddenDataKind.Page => $"{file} (hidden page)",
                HiddenDataKind.Component => $"{file}: {item.ComponentId}",
                HiddenDataKind.HiddenRow => $"{file}: {item.ComponentId} (hidden rows)",
                HiddenDataKind.UncheckedRow => $"{file}: {item.ComponentId} (unchecked rows)",
                _ => throw new ArgumentOutOfRangeException(nameof(item)),
            };
        }

        const string section = RemoveHiddenDataSettingMigration.SectionName;
        const string key = RemoveHiddenDataSettingMigration.SettingName;
        var listed = string.Join(", ", data.Fields.Take(5).Select(Describe));
        var count = data.Fields.Count;
        return finding.RequiresManualWork
            ? new UpgradeMessage(
                "v9 removes data in hidden fields by default when a task ends, and this app has hidden fields that "
                    + $"hold data, such as {listed} ({count} in total). appsettings.json could not be "
                    + $"edited safely, so add \"{section}\": {{ \"{key}\": false }} to it to keep the v8 "
                    + "behavior.",
                UpgradeMessageStatus.Todo
            )
            : new UpgradeMessage(
                "v9 removes data in hidden fields by default when a task ends. This app has hidden fields that "
                    + $"hold data, such as {listed} ({count} in total), so the upgrade set "
                    + $"{section}:{key} to false in appsettings.json to keep the v8 behavior. To use "
                    + "the v9 behavior, remove the setting or set it to true, and set \"removeWhenHidden\": false "
                    + "on components whose data must be kept.",
                UpgradeMessageStatus.Info
            );
    }
}
