using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Studioctl;

internal static partial class UpgradePresentation
{
    private static string NavigationText(UpgradeFinding finding)
    {
        var layout = finding.Subject;
        if (finding.Code == "layouts.navigationUnreadable")
            return $"{layout}: could not check navigation validation because the layout is not valid JSON. Fix the file and run the upgrade again.";
        if (finding.Code == "layouts.navigationUnconverted")
            return $"{layout}: finish the layout conversion and run the upgrade again to check navigation validation.";

        var source = finding.Evidence[1].Path;
        var location = finding.Detail switch
        {
            NavigationLocation invalid => invalid,
            NavigationSettingsFailure failure => failure.Location,
            NavigationOverride change => change.Location,
            _ => throw new InvalidDataException($"Missing navigation detail for {finding.Code}."),
        };
        var property = location.Property.ActionIndex is { } index
            ? $"actions[{index}].{location.Property.Name} (action '{location.Property.ActionId}')"
            : location.Property.Name;
        var setting = $"{layout}, component '{location.ComponentId ?? "<missing id>"}', {property}";
        var level = location.InheritedFrom.ToString().ToLowerInvariant();
        if (finding.Detail is NavigationSettingsFailure unreadable)
        {
            var reason =
                unreadable.Error.Issue == NavigationReadIssue.InvalidRoot
                    ? $"{source} must contain a JSON object."
                    : $"Could not read {source}: {unreadable.Error.Failure?.Diagnostic}";
            return $"{setting}: could not determine inherited validation for v9. {reason} Settings unchanged.";
        }
        if (finding.Detail is not NavigationOverride comparison)
            return $"{setting}: could not compare with {level}-level validation in {source}. Expected a valid page scope and validation type list. Settings unchanged.";

        var difference =
            location.Trigger == NavigationTrigger.BackwardNavigation
                ? $"Backward navigation will now check {DescribeCategories(comparison.After.Categories)} on {DescribePages(comparison.After.Page)}. Previously, this component allowed backward navigation without validation."
                : DescribeChange(comparison.Before, comparison.After, comparison.SamePages, location.Trigger);
        return $"{setting}: overrides {level}-level validation in {source} in v9. {difference} Settings unchanged.";
    }

    private static string DescribeChange(
        NavigationValidation before,
        NavigationValidation after,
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
}
