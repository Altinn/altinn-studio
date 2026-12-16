using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Keeps the v8 hidden-data behavior for apps that depend on it. v9 turns <c>AppSettings:RemoveHiddenData</c> on by
/// default where v8 left it off, deleting data bound only to hidden components and removing hidden repeating-group
/// rows when a task ends. When no settings file configures the key and the layouts can hide bound data, this sets it
/// to <c>false</c> in <c>App/appsettings.json</c>. Runs after conditional rendering conversion and task folder moves so
/// converted <c>hidden</c> expressions are visible and findings name the final paths.
/// </summary>
internal sealed class RemoveHiddenDataSetting : IMigration
{
    private const string SectionName = "AppSettings";
    private const string SettingName = "RemoveHiddenData";
    private static readonly AppPath _baseSettingsPath = AppPath.Parse(
        AppPaths.App + "/" + AppPaths.AppSettingsFileName
    );

    public string Id => "app.removeHiddenDataSetting";
    public string Name => "Hidden data removal";
    public string CleanMessage => "No hidden fields hold data, or RemoveHiddenData is already set";

    public void Define(MigrationBuilder migration)
    {
        var layouts = migration.Reads(FormsAppFiles.Layouts);
        var settings = migration.Edits(FormsAppFiles.AppSettings);
        migration.Runs(run =>
        {
            var settingsFiles = run.Open(settings);
            OpenFile<AppSettingsDocument>? baseSettings = null;
            foreach (var file in settingsFiles)
            {
                if (new AppSettingsParser(file.Document).IsConfigured(V9Settings.RemoveHiddenData))
                    return;

                if (file.Path.Equals(_baseSettingsPath, StringComparison.OrdinalIgnoreCase))
                    baseSettings = file;
            }

            var affected = FindHiddenBoundData(run.Read(layouts));
            if (affected.Count == 0)
                return;

            var settingsPath = baseSettings?.Path ?? _baseSettingsPath;
            ValueList<Evidence> sites =
            [
                new Evidence(settingsPath, Symbol: V9Settings.RemoveHiddenData.Key),
                .. affected.Select(item => new Evidence(item.File, Symbol: item.ComponentId ?? "")),
            ];
            var listed = string.Join(", ", affected.Take(5).Select(item => item.Description));
            var count = affected.Count;

            if (
                baseSettings is not null
                && new AppSettingsWriter(baseSettings.Document, baseSettings.Edit).TrySet(
                    V9Settings.RemoveHiddenData,
                    false
                )
            )
            {
                run.Report(
                    Finding.Changed(
                        "hiddenData.keep",
                        "v9 removes data in hidden fields by default when a task ends. This app has hidden fields that "
                            + $"hold data, such as {listed} ({count} in total), so the upgrade set "
                            + $"{SectionName}:{SettingName} to false in appsettings.json to keep the v8 behavior. To use "
                            + "the v9 behavior, remove the setting or set it to true, and set \"removeWhenHidden\": false "
                            + "on components whose data must be kept.",
                        sites
                    )
                );
                return;
            }

            run.Report(
                Finding.Manual(
                    "hiddenData.review",
                    "v9 removes data in hidden fields by default when a task ends, and this app has hidden fields that "
                        + $"hold data, such as {listed} ({count} in total). appsettings.json could not be "
                        + $"edited safely, so add \"{SectionName}\": {{ \"{SettingName}\": false }} to it to keep the v8 "
                        + "behavior.",
                    sites
                )
            );
        });
    }

    private static List<AffectedItem> FindHiddenBoundData(ValueList<ReadFile<FormsLayoutDocument>> pages)
    {
        var affected = new List<AffectedItem>();
        foreach (var pageFile in pages)
        {
            var parser = new V8LayoutParser(pageFile.Document);
            var components = new List<V8LayoutComponent>(pageFile.Document.Components.Count);
            var componentsById = new Dictionary<string, V8LayoutComponent>(StringComparer.Ordinal);
            foreach (var entry in pageFile.Document.Components)
            {
                if (!parser.TryParse(entry, out var component, out _))
                    continue;

                components.Add(component);
                componentsById.TryAdd(component.Id, component);
            }

            if (parser.TryParsePage(out var page, out _) && page.CanBeHidden && components.Any(HoldsData))
                affected.Add(new AffectedItem(pageFile.Path, null, $"{pageFile.Path} (hidden page)"));

            foreach (var component in components)
            {
                if (component.KeepsDataWhenHidden)
                    continue;

                if (component.CanBeHidden && RemovesBoundData(component, componentsById, []))
                    affected.Add(new AffectedItem(pageFile.Path, component.Id, $"{pageFile.Path}: {component.Id}"));
                else if (component.CanHideRows)
                    affected.Add(
                        new AffectedItem(pageFile.Path, component.Id, $"{pageFile.Path}: {component.Id} (hidden rows)")
                    );
                else if (component.HasCheckedBinding)
                    affected.Add(
                        new AffectedItem(
                            pageFile.Path,
                            component.Id,
                            $"{pageFile.Path}: {component.Id} (unchecked rows)"
                        )
                    );
            }
        }

        return affected;
    }

    // Whether hiding the component removes data: it holds data itself, or a descendant container holds data.
    // A child with removeWhenHidden: false is not removed when its parent is hidden.
    private static bool RemovesBoundData(
        V8LayoutComponent component,
        Dictionary<string, V8LayoutComponent> componentsById,
        HashSet<string> visited
    ) =>
        HoldsData(component)
        || component.Children.Any(id =>
            visited.Add(id)
            && componentsById.TryGetValue(id, out var child)
            && !child.KeepsDataWhenHidden
            && RemovesBoundData(child, componentsById, visited)
        );

    // A hidden upload's files are deleted with it in v9 whether or not it binds anything.
    private static bool HoldsData(V8LayoutComponent component) =>
        (component.BindsDataModel || IsUpload(component)) && !component.KeepsDataWhenHidden;

    private static bool IsUpload(V8LayoutComponent component) =>
        component.Type.Equals("FileUpload", StringComparison.OrdinalIgnoreCase)
        || component.Type.Equals("ImageUpload", StringComparison.OrdinalIgnoreCase);

    private sealed record AffectedItem(AppPath File, string? ComponentId, string Description);
}
