using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Reports component-level navigation validation settings that component-first precedence makes effective in v9.
/// Settings are left in place so the app team can decide whether the changed validation is wanted. Runs after
/// <see cref="TaskFolders"/> so findings name the post-migration files.
/// </summary>
internal sealed class NavigationValidation : IMigration
{
    public string Id => "app.navigationValidation";
    public string Name => "Navigation validation";
    public string CleanMessage => "No navigation validation changes need review";

    public void Define(MigrationBuilder migration)
    {
        var layouts = migration.Reads(FormsAppFiles.Layouts);
        var folderSettings = migration.Reads(FormsAppFiles.UiFolderSettings);
        var globalSettings = migration.Reads(FormsAppFiles.UiSettings);
        var layoutSets = migration.Reads(FormsAppFiles.LayoutSets);
        migration.Runs(run =>
        {
            var pages = run.Read(layouts);
            if (pages.Count == 0)
                return;

            var settingsByPath = new Dictionary<AppPath, ReadFile<FormsUiSettingsDocument>>();
            foreach (var file in run.Read(folderSettings))
                settingsByPath[file.Path] = file;

            var globalFile = run.Read(globalSettings);
            if (globalFile is not null)
                settingsByPath[globalFile.Path] = globalFile;

            var setsFile = run.Read(layoutSets);
            var appInherited = AppLevelInherited(globalFile, setsFile);

            foreach (var pageFile in pages)
            {
                var parser = new V8LayoutParser(pageFile.Document);
                if (!parser.TryParsePage(out var page, out _) || page.IsHidden)
                    continue;

                var taskSettingsFile = TaskSettingsOf(pageFile.Path, settingsByPath);
                var order =
                    taskSettingsFile is not null
                    && new V9UiSettingsParser(taskSettingsFile.Document).TryParsePages(out var listed, out _)
                        ? listed?.InOrder
                        : null;
                var pageName = PageNameOf(pageFile.Path);

                foreach (var entry in pageFile.Document.Components)
                {
                    if (
                        !parser.TryParse(entry, out var component, out _)
                        || component.Hidden is FormsExpression.Bool { Value: true }
                    )
                        continue;

                    foreach (var (propertyName, display, shown, trigger) in ComponentValidations(component))
                    {
                        if (shown is null || !CanNavigate(component, pageName, order, trigger))
                            continue;

                        var inherited = InheritedSetting(pageFile.Path, page, taskSettingsFile, appInherited);
                        if (inherited is null)
                            continue;

                        if (
                            AnalyzeSetting(
                                component.Id,
                                propertyName,
                                display,
                                trigger,
                                shown,
                                pageFile.Path,
                                pageName,
                                order,
                                inherited
                            ) is
                            { } finding
                        )
                            run.Report(finding);
                    }
                }
            }
        });
    }

    private static ReadFile<FormsUiSettingsDocument>? TaskSettingsOf(
        AppPath layoutPath,
        Dictionary<AppPath, ReadFile<FormsUiSettingsDocument>> settingsByPath
    ) =>
        layoutPath.Parent?.Parent is { } folder
            ? settingsByPath.GetValueOrDefault(folder.Combine(AppPaths.TaskSettingsFileName))
            : null;

    private static string PageNameOf(AppPath layoutPath)
    {
        var name = layoutPath.FileName;
        return name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name[..^".json".Length] : name;
    }

    private static Inherited? AppLevelInherited(
        ReadFile<FormsUiSettingsDocument>? globalFile,
        ReadFile<FormsLayoutSetsDocument>? setsFile
    )
    {
        if (globalFile is not null)
        {
            if (
                !new V9UiSettingsParser(globalFile.Document).TryParseGlobalValidationOnNavigation(out var appVal, out _)
            )
                return new Inherited(null, globalFile.Path, "app", Valid: false);
            if (appVal is not null)
                return new Inherited(appVal, globalFile.Path, "app", Valid: true);
        }

        // TaskFolders can stay manual and leave layout-sets.json in place; its uiSettings still need review.
        if (
            setsFile is not null
            && new V8LayoutSetsParser(setsFile.Document).TryParseUiSettings(out var uiSettings, out _)
            && uiSettings is not null
        )
        {
            if (!uiSettings.TryParseValidationOnNavigation(out var legacyVal, out _))
                return new Inherited(null, setsFile.Path, "app", Valid: false);
            if (legacyVal is not null)
                return new Inherited(legacyVal, setsFile.Path, "app", Valid: true);
        }

        return null;
    }

    private static Inherited? InheritedSetting(
        AppPath layoutPath,
        V8LayoutPage page,
        ReadFile<FormsUiSettingsDocument>? taskSettingsFile,
        Inherited? appInherited
    )
    {
        if (page.ValidationOnNavigation is { } pageShown)
        {
            return V9NavigationValidation.TryParse(pageShown, out var pageVal)
                ? new Inherited(pageVal, layoutPath, "page", Valid: true)
                : new Inherited(null, layoutPath, "page", Valid: false);
        }

        if (taskSettingsFile is not null)
        {
            if (
                !new V9UiSettingsParser(taskSettingsFile.Document).TryParsePagesValidationOnNavigation(
                    out var taskVal,
                    out _
                )
            )
                return new Inherited(null, taskSettingsFile.Path, "task", Valid: false);
            if (taskVal is not null)
                return new Inherited(taskVal, taskSettingsFile.Path, "task", Valid: true);
        }

        return appInherited;
    }

    private static IEnumerable<(
        string Name,
        string Display,
        V8ShownValidations? Shown,
        NavigationTrigger Trigger
    )> ComponentValidations(V8LayoutComponent component)
    {
        switch (component)
        {
            case V8NavigationButtons buttons:
                yield return ("validateOnNext", "validateOnNext", buttons.ValidateOnNext, NavigationTrigger.Forward);
                yield return (
                    "validateOnPrevious",
                    "validateOnPrevious",
                    buttons.ValidateOnPrevious,
                    NavigationTrigger.Backward
                );
                break;

            case V8NavigationBar bar:
                yield return (
                    "validateOnForward",
                    "validateOnForward",
                    bar.ValidateOnForward,
                    NavigationTrigger.Forward
                );
                yield return (
                    "validateOnBackward",
                    "validateOnBackward",
                    bar.ValidateOnBackward,
                    NavigationTrigger.Backward
                );
                break;

            case V8CustomButton button:
                foreach (var action in button.Actions)
                {
                    var trigger = action.Type switch
                    {
                        "ClientAction" when action.Id == "previousPage" => NavigationTrigger.Backward,
                        "ClientAction" when action.Id == "nextPage" => NavigationTrigger.Forward,
                        _ => NavigationTrigger.Action,
                    };
                    yield return (
                        "validation",
                        $"actions[{action.Index}].validation (action '{action.Id}')",
                        action.Validation,
                        trigger
                    );
                }
                break;
        }
    }

    private static bool CanNavigate(
        V8LayoutComponent component,
        string pageName,
        ValueList<string>? order,
        NavigationTrigger trigger
    )
    {
        if (trigger == NavigationTrigger.Backward && component is V8NavigationButtons { ShowBackButton: false })
            return false;

        if (trigger == NavigationTrigger.Action || order is null)
            return true;

        var index = IndexOf(order.Value, pageName);
        return index >= 0 && (trigger == NavigationTrigger.Forward ? index < order.Value.Count - 1 : index > 0);
    }

    private static Finding? AnalyzeSetting(
        string componentId,
        string propertyName,
        string propertyDisplay,
        NavigationTrigger trigger,
        V8ShownValidations shown,
        AppPath layoutPath,
        string pageName,
        ValueList<string>? order,
        Inherited inherited
    )
    {
        var setting = $"{layoutPath}, component '{componentId}', {propertyDisplay}";
        ValueList<Evidence> evidence =
        [
            new Evidence(layoutPath, shown.Range.Start.Line, propertyName),
            new Evidence(inherited.Path, Symbol: "validationOnNavigation"),
        ];

        if (
            !inherited.Valid
            || inherited.Value is not { } before
            || !V9NavigationValidation.TryParse(shown, out var after)
        )
            return Finding.Manual(
                "layouts.navigationInvalid",
                $"{setting}: could not compare with {inherited.Level}-level validation in {inherited.Path}. Expected a valid page scope and validation type list. Settings unchanged.",
                evidence
            );

        var beforePages = CheckedPages(before.Page, pageName, order);
        var afterPages = CheckedPages(after.Page, pageName, order);
        var samePages =
            before.Page == after.Page
            || (beforePages is not null && afterPages is not null && beforePages.SetEquals(afterPages));

        // Frontend errors with category 0 match every validation mask, including an empty show list.
        if (trigger != NavigationTrigger.Backward && before.Categories == after.Categories && samePages)
            return null;

        var difference =
            trigger == NavigationTrigger.Backward
                ? $"Backward navigation will now check {DescribeCategories(after.Categories)} on {DescribePages(after.Page)}. Previously, this component allowed backward navigation without validation."
                : DescribeChange(before, after, samePages, trigger);

        return Finding.Manual(
            "layouts.navigationOverride",
            $"{setting}: overrides {inherited.Level}-level validation in {inherited.Path} in v9. {difference} Settings unchanged.",
            evidence
        );
    }

    private static HashSet<string>? CheckedPages(NavigationPageScope scope, string pageName, ValueList<string>? order)
    {
        if (scope == NavigationPageScope.Current)
            return new HashSet<string>([pageName], StringComparer.Ordinal);

        if (order is null)
            return null;

        var index = IndexOf(order.Value, pageName);
        if (index < 0)
            return null;

        return scope == NavigationPageScope.All
            ? new HashSet<string>(order.Value, StringComparer.Ordinal)
            : new HashSet<string>(order.Value.Take(index + 1), StringComparer.Ordinal);
    }

    private static int IndexOf(ValueList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private static string DescribeChange(
        V9NavigationValidation before,
        V9NavigationValidation after,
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
        if (added != NavigationValidationCategories.None)
            changes.Add($"{subject} will also check {DescribeCategories(added)}.");
        if (removed != NavigationValidationCategories.None)
            changes.Add($"{subject} will no longer check {DescribeCategories(removed)}.");
        return string.Join(" ", changes);
    }

    private static string DescribePages(NavigationPageScope scope) =>
        scope switch
        {
            NavigationPageScope.Current => "this page",
            NavigationPageScope.CurrentAndPrevious => "this page and earlier pages",
            _ => "all pages in this task",
        };

    private static string DescribeCategories(NavigationValidationCategories categories)
    {
        if (categories == NavigationValidationCategories.All)
            return "missing required values and other validation errors";
        if (categories == NavigationValidationCategories.AllExceptRequired)
            return "validation errors other than missing required values";
        if (categories == NavigationValidationCategories.None)
            return "validation errors shown immediately";

        var names = new List<string>();
        foreach (
            var (category, name) in new[]
            {
                (NavigationValidationCategories.Required, "missing required values"),
                (NavigationValidationCategories.Schema, "values that do not match the data model"),
                (NavigationValidationCategories.Invalid, "values that cannot be saved"),
                (NavigationValidationCategories.Component, "component validation errors"),
                (NavigationValidationCategories.Expression, "expression validation errors"),
                (NavigationValidationCategories.CustomBackend, "custom backend validation errors"),
                (NavigationValidationCategories.Backend, "other backend validation errors"),
            }
        )
        {
            if ((categories & category) != NavigationValidationCategories.None)
                names.Add(name);
        }
        return string.Join(", ", names);
    }

    private sealed record Inherited(V9NavigationValidation? Value, AppPath Path, string Level, bool Valid);

    private enum NavigationTrigger
    {
        Forward,
        Backward,
        Action,
    }
}
