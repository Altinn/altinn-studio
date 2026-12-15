using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Reports navigation settings that component-first precedence can make effective in v9. Settings stay in
/// place because the app team must decide whether the new validation is wanted. Runs after layout and UI
/// folder migrations so findings name the files the developer will review.
/// </summary>
internal sealed class NavigationValidationAdvisor(UpgradeApp app)
{
    private readonly Dictionary<AppPath, (AppPath File, JsonObject? Root, string? Error)> _settings = new();

    /// <summary>Identifies navigation validation changes for manual review without modifying app files.</summary>
    public static Task<MigrationResult> Analyze(UpgradeApp app, CancellationToken cancellationToken = default) =>
        new NavigationValidationAdvisor(app).Analyze(cancellationToken);

    /// <summary>Identifies navigation validation changes for manual review without modifying app files.</summary>
    public async Task<MigrationResult> Analyze(CancellationToken cancellationToken = default)
    {
        var workspace = await LayoutMigrationWorkspace.Load(app, cancellationToken);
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
                document.Path.Parent?.Parent
                ?? throw new InvalidOperationException($"Layout file has no UI folder: {document.Path.Value}");
            var settings = ReadSettings(folder.Combine(AppPaths.TaskSettingsFileName));
            var order = PageOrder(settings.Root);
            var page = document.Path.FileNameWithoutExtension;
            foreach (var component in NavigationComponents(components))
            {
                foreach (var (propertyName, propertyDisplay, config, trigger) in ValidationSettings(component))
                {
                    if (config is null || !CanNavigate(data, component, page, order, trigger))
                        continue;

                    var inherited = InheritedSetting(data, document.Path, settings, workspace.UiPath);
                    if (inherited is null)
                        continue;

                    if (
                        AnalyzeSetting(
                            StringValue(component["id"]),
                            propertyName,
                            propertyDisplay,
                            trigger,
                            config,
                            document.Path,
                            page,
                            order,
                            inherited.Value
                        ) is
                        { } finding
                    )
                        builder.Findings.Add(finding);
                }
            }
        }

        // A failed layout read cannot count as a clean navigation check.
        foreach (var issue in workspace.UnreadableFiles)
        {
            var path = app.EvidencePath(issue.Path);
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "layouts.navigationUnreadable",
                    $"{path.Value}: could not check navigation validation because the layout is not valid JSON. Fix the file and run the upgrade again.",
                    [UpgradeEvidence.File(path)]
                )
            );
        }
        foreach (var file in workspace.ManualLayouts)
        {
            builder.Findings.Add(
                UpgradeFinding.Manual(
                    "layouts.navigationUnconverted",
                    $"{file.RelativePath}: finish the layout conversion and run the upgrade again to check navigation validation.",
                    [UpgradeEvidence.File(file.EvidencePath)]
                )
            );
        }
        return builder.Build();
    }

    private UpgradeFinding? AnalyzeSetting(
        string? componentId,
        string propertyName,
        string propertyDisplay,
        NavigationTrigger trigger,
        JsonNode config,
        AppPath layoutFile,
        string page,
        string[]? order,
        (JsonNode? Config, AppPath File, string Level, string? Error) inherited
    )
    {
        var layout = app.EvidencePath(layoutFile);
        var source = app.EvidencePath(inherited.File);
        var setting = $"{layout.Value}, component '{componentId ?? "<missing id>"}', {propertyDisplay}";
        UpgradeEvidence[] evidence =
        [
            UpgradeEvidence.File(layout, symbol: propertyName),
            UpgradeEvidence.File(source, symbol: "validationOnNavigation"),
        ];

        if (inherited.Error is { } error)
            return UpgradeFinding.Manual(
                "layouts.navigationSettingsFailed",
                $"{setting}: could not determine inherited validation for v9. {error} Settings unchanged.",
                evidence
            );

        if (!TryReadValidation(config, out var after) || !TryReadValidation(inherited.Config, out var before))
            return UpgradeFinding.Manual(
                "layouts.navigationInvalid",
                $"{setting}: could not compare with {inherited.Level}-level validation in {source.Value}. Expected a valid page scope and validation type list. Settings unchanged.",
                evidence
            );

        var beforePages = CheckedPages(before.Page, page, order);
        var afterPages = CheckedPages(after.Page, page, order);
        var samePages =
            before.Page == after.Page
            || (beforePages is not null && afterPages is not null && beforePages.SetEquals(afterPages));
        // Frontend errors with category 0 match every validation mask, including an empty show list.
        if (trigger != NavigationTrigger.BackwardNavigation && before.Categories == after.Categories && samePages)
            return null;

        var difference =
            trigger == NavigationTrigger.BackwardNavigation
                ? $"Backward navigation will now check {DescribeCategories(after.Categories)} on {DescribePages(after.Page)}. Previously, this component allowed backward navigation without validation."
                : DescribeChange(before, after, samePages, trigger);
        return UpgradeFinding.Manual(
            "layouts.navigationOverride",
            $"{setting}: overrides {inherited.Level}-level validation in {source.Value} in v9. {difference} Settings unchanged.",
            evidence
        );
    }

    private static IEnumerable<(
        string Name,
        string Display,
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
                yield return (
                    "validation",
                    $"actions[{index}].validation (action '{id}')",
                    action["validation"],
                    trigger
                );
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
            yield return (property, property, component[property], trigger);
    }

    private (JsonNode? Config, AppPath File, string Level, string? Error)? InheritedSetting(
        JsonObject data,
        AppPath layout,
        (AppPath File, JsonObject? Root, string? Error) task,
        AppPath ui
    )
    {
        if (data["validationOnNavigation"] is { } page)
            return (page, layout, "page", null);
        if (task.Error is not null)
            return (null, task.File, "task", task.Error);
        if (task.Root?["pages"] is JsonObject pages && pages["validationOnNavigation"] is { } local)
            return (local, task.File, "task", null);

        var global = ReadSettings(ui.Combine(AppPaths.TaskSettingsFileName));
        if (global.Error is not null)
            return (null, global.File, "app", global.Error);
        if (global.Root?["validationOnNavigation"] is { } globalConfig)
            return (globalConfig, global.File, "app", null);

        // The folder migration can be held back by other TODOs. Its legacy app settings still need review.
        var legacy = ReadSettings(ui.Combine(AppPaths.LayoutSetsFileName));
        if (legacy.Error is not null)
            return (null, legacy.File, "app", legacy.Error);
        return legacy.Root?["uiSettings"] is JsonObject oldSettings && oldSettings["validationOnNavigation"] is { } old
            ? (old, legacy.File, "app", null)
            : null;
    }

    private (AppPath File, JsonObject? Root, string? Error) ReadSettings(AppPath file)
    {
        if (_settings.TryGetValue(file, out var cached))
            return cached;
        (AppPath File, JsonObject? Root, string? Error) result;
        var evidence = app.EvidencePath(file);
        try
        {
            if (app.Read(file) is not { } read)
                result = (file, null, null);
            else if (!read.TryDecodeUtf8(out var decoded))
                result = (
                    read.Path,
                    null,
                    $"Could not read {app.EvidencePath(read.Path).Value}: The file is not valid UTF-8."
                );
            else
            {
                var root = JsonNode.Parse(decoded.Text, documentOptions: AppJsonOptions.Document) as JsonObject;
                result = root is not null
                    ? (read.Path, root, null)
                    : (read.Path, null, $"{app.EvidencePath(read.Path).Value} must contain a JSON object.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            result = (file, null, $"Could not read {evidence.Value}: {exception.Message}");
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

    private static bool TryReadValidation(JsonNode? node, out (string Page, NavigationCategories Categories) validation)
    {
        validation = ("current", NavigationCategories.None);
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
        validation = (page, categories);
        return true;
    }

    private static string DescribeChange(
        (string Page, NavigationCategories Categories) before,
        (string Page, NavigationCategories Categories) after,
        bool samePages,
        NavigationTrigger trigger
    )
    {
        var subject = trigger == NavigationTrigger.Action ? "This action" : "Forward navigation";
        var changes = new List<string>();
        if (!samePages)
            changes.Add(
                $"{subject} will validate {DescribePages(after.Page)} instead of {DescribePages(before.Page)}."
            );
        var added = after.Categories & ~before.Categories;
        var removed = before.Categories & ~after.Categories;
        if (added != NavigationCategories.None)
            changes.Add($"{subject} will also check {DescribeCategories(added)}.");
        if (removed != NavigationCategories.None)
            changes.Add($"{subject} will no longer check {DescribeCategories(removed)}.");
        return string.Join(" ", changes);
    }

    private static string DescribePages(string scope) =>
        scope switch
        {
            "current" => "this page",
            "currentAndPrevious" => "this page and earlier pages",
            _ => "all pages in this task",
        };

    private static string DescribeCategories(NavigationCategories categories)
    {
        if (categories == NavigationCategories.All)
            return "missing required values and other validation errors";
        if (categories == NavigationCategories.AllExceptRequired)
            return "validation errors other than missing required values";
        if (categories == NavigationCategories.None)
            return "validation errors shown immediately";
        var names = new List<string>();
        foreach (
            var (category, name) in new[]
            {
                (NavigationCategories.Required, "missing required values"),
                (NavigationCategories.Schema, "values that do not match the data model"),
                (NavigationCategories.Invalid, "values that cannot be saved"),
                (NavigationCategories.Component, "component validation errors"),
                (NavigationCategories.Expression, "expression validation errors"),
                (NavigationCategories.CustomBackend, "custom backend validation errors"),
                (NavigationCategories.Backend, "other backend validation errors"),
            }
        )
            if ((categories & category) != NavigationCategories.None)
                names.Add(name);
        return string.Join(", ", names);
    }

    private enum NavigationTrigger
    {
        ForwardNavigation,
        BackwardNavigation,
        Action,
    }

    // Expand the collections into actual categories: All and an explicit list of all categories perform
    // the same checks, even though the frontend's bit masks reserve additional bits for future categories.
    [Flags]
    private enum NavigationCategories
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
}
