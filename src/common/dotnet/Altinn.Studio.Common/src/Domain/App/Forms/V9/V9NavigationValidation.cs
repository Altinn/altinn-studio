using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>Which pages a navigation validation checks before moving on.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum NavigationPageScope
{
    /// <summary>Only the current page (<c>current</c>, the default when <c>page</c> is omitted).</summary>
    Current,

    /// <summary>The current page and all earlier pages in the task's page order (<c>currentAndPrevious</c>).</summary>
    CurrentAndPrevious,

    /// <summary>Every page in the task (<c>all</c>).</summary>
    All,
}

/// <summary>
/// The validation categories checked when navigating. Collection names (<c>All</c>, <c>AllExceptRequired</c>,
/// <c>AllIncludingBackend</c>) expand to their member categories so equivalent configurations compare equal.
/// </summary>
[Flags]
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum NavigationValidationCategories
{
    /// <summary>No additional categories beyond immediately shown frontend errors.</summary>
    None = 0,

    /// <summary>Schema validation errors.</summary>
    Schema = 1,

    /// <summary>Component validation errors.</summary>
    Component = 2,

    /// <summary>Expression validation errors.</summary>
    Expression = 4,

    /// <summary>Custom backend validation errors.</summary>
    CustomBackend = 8,

    /// <summary>Values that cannot be saved.</summary>
    Invalid = 16,

    /// <summary>Missing required values.</summary>
    Required = 32,

    /// <summary>Other backend validation errors.</summary>
    Backend = 64,

    /// <summary>All categories except <see cref="Required"/> and <see cref="Backend"/>.</summary>
    AllExceptRequired = Schema | Component | Expression | CustomBackend | Invalid,

    /// <summary>All standard categories except <see cref="Backend"/>.</summary>
    All = AllExceptRequired | Required,

    /// <summary>All categories including <see cref="Backend"/>.</summary>
    AllIncludingBackend = All | Backend,
}

/// <summary>
/// A parsed navigation validation configuration: which pages are checked and which validation categories are shown.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V9NavigationValidation
{
    internal const string ValidationOnNavigationName = "validationOnNavigation";
    internal const string PageName = "page";
    internal const string ShowName = "show";

    internal V9NavigationValidation(NavigationPageScope page, NavigationValidationCategories categories)
    {
        Page = page;
        Categories = categories;
    }

    /// <summary>Which pages are checked.</summary>
    public NavigationPageScope Page { get; }

    /// <summary>Which validation categories are shown.</summary>
    public NavigationValidationCategories Categories { get; }

    /// <summary>
    /// Parses a <see cref="V8ShownValidations"/> into a valid <see cref="V9NavigationValidation"/>, or returns
    /// <c>false</c> when its page scope or any category name is unknown.
    /// </summary>
    public static bool TryParse(V8ShownValidations shown, [NotNullWhen(true)] out V9NavigationValidation? value)
    {
        SerializationCompat.ThrowIfNull(shown, nameof(shown));
        value = null;
        if (!TryParseScope(shown.Page, out NavigationPageScope scope))
        {
            return false;
        }

        NavigationValidationCategories categories = NavigationValidationCategories.None;
        foreach (string name in shown.Types)
        {
            if (!TryParseCategory(name, out NavigationValidationCategories category))
            {
                return false;
            }

            categories |= category;
        }

        value = new V9NavigationValidation(scope, categories);
        return true;
    }

    // Parses a validationOnNavigation object inside a JSON container (exact case, as the frontend reads it).
    internal static bool TryRead(
        NanoJsonValue container,
        string path,
        Func<NanoJsonValue, TextRange> rangeOf,
        out V9NavigationValidation? value,
        [NotNullWhen(false)] out AppFileProblem? problem
    )
    {
        value = null;
        problem = null;
        int count = AppFileJson.Find(
            container,
            ValidationOnNavigationName,
            out NanoJsonProperty member,
            exactCase: true
        );
        if (count > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path, rangeOf(member.Value));
            return false;
        }

        if (count == 0 || member.Value.Type == NanoJsonType.Null)
        {
            return true;
        }

        if (member.Value.Type != NanoJsonType.Object)
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path, rangeOf(member.Value));
            return false;
        }

        NanoJsonValue obj = member.Value;
        int showCount = AppFileJson.Find(obj, ShowName, out NanoJsonProperty showProp, exactCase: true);
        if (showCount > 1)
        {
            problem = new AppFileProblem(AppFileProblemKind.Repeated, path + "/" + ShowName, rangeOf(showProp.Value));
            return false;
        }

        if (showCount == 0 || showProp.Value.Type != NanoJsonType.Array)
        {
            problem = new AppFileProblem(
                showCount == 0 ? AppFileProblemKind.Missing : AppFileProblemKind.WrongType,
                path + "/" + ShowName,
                rangeOf(showCount == 0 ? obj : showProp.Value)
            );
            return false;
        }

        if (
            !AppFileJson.TryReadString(
                obj,
                PageName,
                out string? pageText,
                out AppFileProblemKind pageWrong,
                out NanoJsonValue pageAt,
                exactCase: true
            )
        )
        {
            problem = new AppFileProblem(pageWrong, path + "/" + PageName, rangeOf(pageAt));
            return false;
        }

        if (!TryParseScope(pageText, out NavigationPageScope scope))
        {
            problem = new AppFileProblem(AppFileProblemKind.WrongType, path + "/" + PageName, rangeOf(pageAt));
            return false;
        }

        NavigationValidationCategories categories = NavigationValidationCategories.None;
        int index = 0;
        foreach (NanoJsonValue item in showProp.Value.EnumerateArray())
        {
            if (
                !item.TryGetString(out string name)
                || !TryParseCategory(name, out NavigationValidationCategories category)
            )
            {
                problem = new AppFileProblem(AppFileProblemKind.WrongType, $"{path}/{ShowName}/{index}", rangeOf(item));
                return false;
            }

            categories |= category;
            index++;
        }

        value = new V9NavigationValidation(scope, categories);
        return true;
    }

    internal static bool TryParseScope(string? value, out NavigationPageScope scope)
    {
        if (value is null || string.Equals(value, "current", StringComparison.Ordinal))
        {
            scope = NavigationPageScope.Current;
            return true;
        }

        if (string.Equals(value, "currentAndPrevious", StringComparison.Ordinal))
        {
            scope = NavigationPageScope.CurrentAndPrevious;
            return true;
        }

        if (string.Equals(value, "all", StringComparison.Ordinal))
        {
            scope = NavigationPageScope.All;
            return true;
        }

        scope = NavigationPageScope.Current;
        return false;
    }

    internal static bool TryParseCategory(string name, out NavigationValidationCategories category)
    {
        switch (name)
        {
            case "Schema":
                category = NavigationValidationCategories.Schema;
                return true;
            case "Component":
                category = NavigationValidationCategories.Component;
                return true;
            case "Expression":
                category = NavigationValidationCategories.Expression;
                return true;
            case "CustomBackend":
                category = NavigationValidationCategories.CustomBackend;
                return true;
            case "Invalid":
                category = NavigationValidationCategories.Invalid;
                return true;
            case "Required":
                category = NavigationValidationCategories.Required;
                return true;
            case "Backend":
                category = NavigationValidationCategories.Backend;
                return true;
            case "AllExceptRequired":
                category = NavigationValidationCategories.AllExceptRequired;
                return true;
            case "All":
                category = NavigationValidationCategories.All;
                return true;
            case "AllIncludingBackend":
                category = NavigationValidationCategories.AllIncludingBackend;
                return true;
            default:
                category = NavigationValidationCategories.None;
                return false;
        }
    }
}
