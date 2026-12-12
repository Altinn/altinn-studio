using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Reports navigation settings that component-first precedence can make effective in v9. Settings stay in
/// place because the app team must decide whether the new validation is wanted. Runs after layout and UI
/// folder migrations so findings name the files the developer will review.
/// </summary>
internal sealed class NavigationValidationAdvisor(string projectFolder)
{
    private readonly Dictionary<string, SettingsFile> _settings = new(StringComparer.Ordinal);

    /// <summary>Identifies navigation validation changes for manual review without modifying app files.</summary>
    public async Task<MigrationResult> Analyze()
    {
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder);
        var builder = new MigrationResultBuilder();
        if (workspace is null)
            return builder.Build();

        foreach (var document in workspace.Documents)
        {
            if (
                document.Root is not JsonObject root
                || root["data"] is not JsonObject data
                || data["layout"] is not JsonArray components
            )
                continue;

            var folder =
                Path.GetDirectoryName(Path.GetDirectoryName(document.FilePath))
                ?? throw new InvalidOperationException($"Layout file has no UI folder: {document.FilePath}");
            var settings = ReadSettings(Path.Combine(folder, AppPaths.TaskSettingsFileName));
            var order = PageOrder(settings.Root);
            var page = Path.GetFileNameWithoutExtension(document.FilePath);
            foreach (var component in NavigationComponents(components))
            {
                foreach (var (property, config, trigger) in ValidationSettings(component))
                {
                    if (config is null || !CanNavigate(data, component, page, order, trigger))
                        continue;

                    var inherited = InheritedSetting(data, document.FilePath, settings, workspace.UiDirectory);
                    if (inherited is null)
                        continue;

                    var location = new NavigationLocation(
                        StringValue(component["id"]),
                        property,
                        trigger,
                        inherited.Level
                    );
                    var context = new PageContext(document.FilePath, page, order);
                    if (AnalyzeSetting(location, config, context, inherited) is { } finding)
                        builder.Findings.Add(finding);
                }
            }
        }

        // A failed layout read cannot count as a clean navigation check.
        foreach (var issue in workspace.UnreadableFiles)
            builder.Findings.Add(Unchecked("layouts.navigationUnreadable", issue.FilePath));
        foreach (var file in workspace.ManualConversionFiles)
            builder.Findings.Add(Unchecked("layouts.navigationUnconverted", file));
        return builder.Build();

        UpgradeFinding Unchecked(string code, string file)
        {
            var path = UpgradeEvidence.Relative(projectFolder, file);
            return UpgradeFinding.Manual(code, subject: path, evidence: [UpgradeEvidence.File(path)]);
        }
    }

    private UpgradeFinding? AnalyzeSetting(
        NavigationLocation location,
        JsonNode config,
        PageContext context,
        InheritedValidation inherited
    )
    {
        if (inherited.Error is { } error)
            return Manual("layouts.navigationSettingsFailed", new NavigationSettingsFailure(location, error));

        if (!TryReadValidation(config, out var after) || !TryReadValidation(inherited.Config, out var before))
            return Manual("layouts.navigationInvalid", location);

        var beforePages = CheckedPages(before.Page, context.Page, context.Order);
        var afterPages = CheckedPages(after.Page, context.Page, context.Order);
        var samePages =
            before.Page == after.Page
            || (beforePages is not null && afterPages is not null && beforePages.SetEquals(afterPages));
        // Frontend errors with category 0 match every validation mask, including an empty show list.
        if (
            location.Trigger != NavigationTrigger.BackwardNavigation
            && before.Categories == after.Categories
            && samePages
        )
            return null;

        return Manual("layouts.navigationOverride", new NavigationOverride(location, before, after, samePages));

        UpgradeFinding Manual(string code, UpgradeDetail detail)
        {
            var layout = UpgradeEvidence.Relative(projectFolder, context.File);
            var source = UpgradeEvidence.Relative(projectFolder, inherited.File);
            return UpgradeFinding.Manual(
                code,
                detail,
                layout,
                [
                    UpgradeEvidence.File(layout, symbol: location.Property.Name),
                    UpgradeEvidence.File(source, symbol: "validationOnNavigation"),
                ]
            );
        }
    }

    private static IEnumerable<(
        NavigationProperty Property,
        JsonNode? Config,
        NavigationTrigger Trigger
    )> ValidationSettings(JsonObject component)
    {
        var type = StringValue(component["type"]);
        if (string.Equals(type, "CustomButton", StringComparison.OrdinalIgnoreCase))
        {
            if (component["actions"] is not JsonArray actions)
                yield break;
            for (var index = 0; index < actions.Count; index++)
            {
                if (actions[index] is not JsonObject action)
                    continue;
                var id = StringValue(action["id"]);
                var trigger = StringValue(action["type"]) switch
                {
                    "ClientAction" when id == "previousPage" => NavigationTrigger.BackwardNavigation,
                    "ClientAction" when id == "nextPage" => NavigationTrigger.ForwardNavigation,
                    _ => NavigationTrigger.Action,
                };
                yield return (new NavigationProperty("validation", index, id), action["validation"], trigger);
            }
            yield break;
        }

        var properties = string.Equals(type, "NavigationButtons", StringComparison.OrdinalIgnoreCase)
            ? new[]
            {
                ("validateOnNext", NavigationTrigger.ForwardNavigation),
                ("validateOnPrevious", NavigationTrigger.BackwardNavigation),
            }
            :
            [
                ("validateOnForward", NavigationTrigger.ForwardNavigation),
                ("validateOnBackward", NavigationTrigger.BackwardNavigation),
            ];
        foreach (var (property, trigger) in properties)
            yield return (new NavigationProperty(property), component[property], trigger);
    }

    private InheritedValidation? InheritedSetting(JsonObject data, string layout, SettingsFile task, string ui)
    {
        if (data["validationOnNavigation"] is { } page)
            return new InheritedValidation(page, layout, NavigationLevel.Page);
        if (task.Error is not null)
            return new InheritedValidation(null, task.File, NavigationLevel.Task, task.Error);
        if (task.Root?["pages"] is JsonObject pages && pages["validationOnNavigation"] is { } local)
            return new InheritedValidation(local, task.File, NavigationLevel.Task);

        var global = ReadSettings(Path.Combine(ui, AppPaths.TaskSettingsFileName));
        if (global.Error is not null)
            return new InheritedValidation(null, global.File, NavigationLevel.App, global.Error);
        if (global.Root?["validationOnNavigation"] is { } app)
            return new InheritedValidation(app, global.File, NavigationLevel.App);

        // The folder migration can be held back by other TODOs. Its legacy app settings still need review.
        var legacy = ReadSettings(Path.Combine(ui, AppPaths.LayoutSetsFileName));
        if (legacy.Error is not null)
            return new InheritedValidation(null, legacy.File, NavigationLevel.App, legacy.Error);
        return legacy.Root?["uiSettings"] is JsonObject oldSettings && oldSettings["validationOnNavigation"] is { } old
            ? new InheritedValidation(old, legacy.File, NavigationLevel.App)
            : null;
    }

    private SettingsFile ReadSettings(string file)
    {
        if (_settings.TryGetValue(file, out var cached))
            return cached;
        SettingsFile result;
        try
        {
            if (!File.Exists(file))
                result = new SettingsFile(file, null);
            else
            {
                var text = Utf8TextFile.Decode(File.ReadAllBytes(file)).Text;
                var root = JsonNode.Parse(text, documentOptions: TaskUiSettings.JsonOptions) as JsonObject;
                result = root is not null
                    ? new SettingsFile(file, root)
                    : new SettingsFile(file, null, new NavigationReadError(NavigationReadIssue.InvalidRoot));
            }
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException)
        {
            result = new SettingsFile(
                file,
                null,
                new NavigationReadError(NavigationReadIssue.Unreadable, FileFailure.From(exception))
            );
        }
        _settings.Add(file, result);
        return result;
    }

    private static IEnumerable<JsonObject> NavigationComponents(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            if (IsTrue(obj["hidden"]))
                yield break;
            var type = StringValue(obj["type"]);
            if (
                string.Equals(type, "NavigationButtons", StringComparison.OrdinalIgnoreCase)
                || string.Equals(type, "NavigationBar", StringComparison.OrdinalIgnoreCase)
                || string.Equals(type, "CustomButton", StringComparison.OrdinalIgnoreCase)
            )
                yield return obj;
            foreach (var child in obj.Select(property => property.Value).OfType<JsonNode>())
            {
                foreach (var component in NavigationComponents(child))
                    yield return component;
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array.OfType<JsonNode>())
            {
                foreach (var component in NavigationComponents(child))
                    yield return component;
            }
        }
    }

    private static bool CanNavigate(
        JsonObject data,
        JsonObject component,
        string page,
        string[]? order,
        NavigationTrigger trigger
    )
    {
        if (IsTrue(data["hidden"]) || IsTrue(component["hidden"]))
            return false;
        if (
            trigger == NavigationTrigger.BackwardNavigation
            && string.Equals(StringValue(component["type"]), "NavigationButtons", StringComparison.OrdinalIgnoreCase)
            && component["showBackButton"] is JsonValue back
            && back.TryGetValue<bool>(out var showBack)
            && !showBack
        )
            return false;
        if (trigger == NavigationTrigger.Action || order is null)
            return true;
        var index = Array.IndexOf(order, page);
        return index >= 0 && (trigger == NavigationTrigger.ForwardNavigation ? index < order.Length - 1 : index > 0);
    }

    private static bool IsTrue(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var boolean) && boolean;

    private static string? StringValue(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string[]? PageOrder(JsonObject? settings)
    {
        if (settings?["pages"] is not JsonObject pages)
            return null;
        if (pages["order"] is JsonArray order)
            return order.Select(StringValue).OfType<string>().ToArray();
        return pages["groups"] is JsonArray groups
            ? groups
                .OfType<JsonObject>()
                .SelectMany(group =>
                    group["order"] is JsonArray items ? items.Select(StringValue).OfType<string>() : []
                )
                .ToArray()
            : null;
    }

    private static HashSet<string>? CheckedPages(string scope, string page, string[]? order) =>
        scope switch
        {
            "current" => new HashSet<string>([page], StringComparer.Ordinal),
            _ when order is null || !order.Contains(page, StringComparer.Ordinal) => null,
            "all" => new HashSet<string>(order, StringComparer.Ordinal),
            _ => new HashSet<string>(order.Take(Array.IndexOf(order, page) + 1), StringComparer.Ordinal),
        };

    private static bool TryReadValidation(JsonNode? node, out NavigationValidation validation)
    {
        validation = new NavigationValidation("current", NavigationCategories.None);
        if (node is not JsonObject obj || obj["show"] is not JsonArray show)
            return false;
        var page = obj["page"] is null ? "current" : StringValue(obj["page"]);
        if (page is not ("current" or "currentAndPrevious" or "all"))
            return false;
        var categories = NavigationCategories.None;
        foreach (var item in show)
        {
            if (
                StringValue(item) is not { } name
                || !Enum.TryParse<NavigationCategories>(name, out var category)
                || Enum.GetName(category) != name
                || category == NavigationCategories.None
            )
                return false;
            categories |= category;
        }
        validation = new NavigationValidation(page, categories);
        return true;
    }

    private sealed record SettingsFile(string File, JsonObject? Root, NavigationReadError? Error = null);

    private sealed record InheritedValidation(
        JsonNode? Config,
        string File,
        NavigationLevel Level,
        NavigationReadError? Error = null
    );

    private sealed record PageContext(string File, string Page, string[]? Order);
}

internal enum NavigationTrigger
{
    ForwardNavigation,
    BackwardNavigation,
    Action,
}

internal enum NavigationLevel
{
    Page,
    Task,
    App,
}

internal enum NavigationReadIssue
{
    InvalidRoot,
    Unreadable,
}

internal sealed record NavigationProperty(string Name, int? ActionIndex = null, string? ActionId = null);

internal sealed record NavigationLocation(
    string? ComponentId,
    NavigationProperty Property,
    NavigationTrigger Trigger,
    NavigationLevel InheritedFrom
) : UpgradeDetail;

internal sealed record NavigationReadError(NavigationReadIssue Issue, FileFailure? Failure = null);

internal sealed record NavigationSettingsFailure(NavigationLocation Location, NavigationReadError Error)
    : UpgradeDetail;

internal sealed record NavigationValidation(string Page, NavigationCategories Categories);

internal sealed record NavigationOverride(
    NavigationLocation Location,
    NavigationValidation Before,
    NavigationValidation After,
    bool SamePages
) : UpgradeDetail;

// Expand the collections into actual categories: All and an explicit list of all categories perform
// the same checks, even though the frontend's bit masks reserve additional bits for future categories.
[Flags]
internal enum NavigationCategories
{
    None = 0,
    Schema = 1,
    Component = 2,
    Expression = 4,
    CustomBackend = 8,
    Invalid = 16,
    Required = 32,
    Backend = 64,
    AllExceptRequired = Schema | Component | Expression | CustomBackend | Invalid,
    All = AllExceptRequired | Required,
    AllIncludingBackend = All | Backend,
}
