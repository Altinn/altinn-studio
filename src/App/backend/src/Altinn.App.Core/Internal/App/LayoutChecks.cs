using System.Collections.Frozen;
using System.Collections.Immutable;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Core.Models.Layout.Components.Base;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// Checks the parsed layouts for what would fail, or never show, when the app runs, and reports it with the file it is
/// in: an error for what breaks the app, a diagnostic for what the app can run with.
/// </summary>
internal static class LayoutChecks
{
    // Functions only the frontend has. The backend throws when it evaluates them.
    private static readonly FrozenSet<ExpressionFunction> _frontendOnly = new[]
    {
        ExpressionFunction.value,
        ExpressionFunction.displayValue,
        ExpressionFunction.optionLabel,
        ExpressionFunction.formatNumber,
        ExpressionFunction.linkToComponent,
        ExpressionFunction.linkToPage,
        ExpressionFunction.authContext,
        ExpressionFunction.externalApi,
        ExpressionFunction._experimentalSelectAndMap,
    }.ToFrozenSet();

    /// <summary>
    /// The functions only the frontend has.
    /// </summary>
    internal static IReadOnlySet<ExpressionFunction> FrontendOnlyFunctions => _frontendOnly;

    /// <summary>
    /// Checks the pages of a parsed folder.
    /// </summary>
    public static void CheckFolder(
        UiFolderComponent folder,
        UiFolderFiles folderFiles,
        string? pdfLayout,
        IReadOnlySet<string> dataTypeIds,
        AppRuntimeValues runtimeValues,
        AppFileProblems problems
    )
    {
        var pageOfComponent = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var page in folder.Pages)
        {
            var path = PagePath(folder.Name, page.PageId);
            CheckExpression(
                page.Hidden,
                "The page",
                "hidden",
                Evaluated.Hidden,
                path,
                runtimeValues,
                dataTypeIds,
                problems
            );
            foreach (var component in page.AllComponents)
            {
                if (!pageOfComponent.TryAdd(component.Id, page.PageId))
                {
                    problems.Error(
                        path,
                        $"The component id '{component.Id}' is also used on the page '{pageOfComponent[component.Id]}'."
                    );
                }
                CheckComponent(component, path, runtimeValues, dataTypeIds, problems);
            }
        }

        var shown = folder.Pages.Select(page => page.PageId).ToHashSet(StringComparer.Ordinal);
        foreach (var page in folderFiles.GetLayoutPages())
        {
            if (!shown.Contains(page) && page != pdfLayout)
            {
                problems.Diagnostic(
                    LogLevel.Warning,
                    PagePath(folder.Name, page),
                    $"The page is not in pages.order in ui/{folder.Name}/Settings.json, so it is never shown."
                );
            }
        }
    }

    /// <summary>
    /// Checks that every subform shows a layout folder that exists.
    /// </summary>
    public static void CheckSubforms(
        ImmutableArray<UiFolderComponent> folders,
        IReadOnlySet<string> foldersWithSettings,
        AppFileProblems problems
    )
    {
        foreach (var folder in folders)
        {
            foreach (var page in folder.Pages)
            {
                foreach (var subform in page.AllComponents.OfType<SubFormComponent>())
                {
                    if (!foldersWithSettings.Contains(subform.LayoutSetId))
                    {
                        problems.Error(
                            PagePath(folder.Name, page.PageId),
                            $"Component '{subform.Id}' shows the layout folder '{subform.LayoutSetId}', which has no "
                                + "Settings.json."
                        );
                    }
                }
            }
        }
    }

    private static void CheckComponent(
        BaseComponent component,
        string path,
        AppRuntimeValues runtimeValues,
        IReadOnlySet<string> dataTypeIds,
        AppFileProblems problems
    )
    {
        var who = $"Component '{component.Id}'";
        foreach (var (bindingName, binding) in component.DataModelBindings)
        {
            if (binding.DataType is { } dataType && !dataTypeIds.Contains(dataType))
            {
                problems.Error(
                    path,
                    $"{who} binds '{bindingName}' to the data type '{dataType}', which is not in "
                        + "config/applicationmetadata.json."
                );
            }
        }

        CheckExpression(component.Hidden, who, "hidden", Evaluated.Hidden, path, runtimeValues, dataTypeIds, problems);
        CheckExpression(
            component.RemoveWhenHidden,
            who,
            "removeWhenHidden",
            Evaluated.Hidden,
            path,
            runtimeValues,
            dataTypeIds,
            problems
        );
        CheckExpression(
            component.Required,
            who,
            "required",
            Evaluated.Required,
            path,
            runtimeValues,
            dataTypeIds,
            problems
        );
        CheckExpression(
            component.ReadOnly,
            who,
            "readOnly",
            Evaluated.None,
            path,
            runtimeValues,
            dataTypeIds,
            problems
        );
        foreach (var (key, expression) in component.TextResourceBindings)
        {
            CheckExpression(
                expression,
                who,
                $"textResourceBindings.{key}",
                Evaluated.None,
                path,
                runtimeValues,
                dataTypeIds,
                problems
            );
        }
        if (component is RepeatingGroupComponent group)
        {
            CheckExpression(
                group.HiddenRow,
                who,
                "hiddenRow",
                Evaluated.Hidden,
                path,
                runtimeValues,
                dataTypeIds,
                problems
            );
        }
    }

    // Which setting makes the backend evaluate an expression
    private enum Evaluated
    {
        None,
        Hidden,
        Required,
    }

    private static void CheckExpression(
        Expression expression,
        string who,
        string property,
        Evaluated evaluated,
        string path,
        AppRuntimeValues runtimeValues,
        IReadOnlySet<string> dataTypeIds,
        AppFileProblems problems
    )
    {
        var evaluatedBecause = evaluated switch
        {
            Evaluated.Hidden => runtimeValues.EvaluatesHiddenBecause,
            Evaluated.Required => runtimeValues.EvaluatesRequiredBecause,
            _ => null,
        };
        foreach (var call in Calls(expression))
        {
            if (call.Function == ExpressionFunction.INVALID)
            {
                var name = call.Args is [{ IsLiteralString: true } nameArg, ..] ? nameArg.ValueUnion.String : "?";
                problems.Error(
                    path,
                    $"{who} uses the function '{name}' in {property}, which neither the frontend nor the backend has."
                );
            }
            else if (evaluatedBecause is not null && _frontendOnly.Contains(call.Function))
            {
                problems.Error(
                    path,
                    $"{who} uses the function '{call.Function}' in {property}, which only the frontend has, but the "
                        + $"backend evaluates {property} because {evaluatedBecause}."
                );
            }
            else if (
                call.Function == ExpressionFunction.dataModel
                && call.Args is [_, { IsLiteralString: true } dataTypeArg, ..]
                && dataTypeArg.ValueUnion.String is { } dataType
                && !dataTypeIds.Contains(dataType)
            )
            {
                problems.Error(
                    path,
                    $"{who} uses the data type '{dataType}' in {property}, which is not in "
                        + "config/applicationmetadata.json."
                );
            }
        }
    }

    // Every function call in the expression, including those in its arguments
    private static IEnumerable<Expression> Calls(Expression expression)
    {
        if (expression.IsLiteralValue)
        {
            yield break;
        }

        yield return expression;
        foreach (var arg in expression.Args)
        {
            foreach (var call in Calls(arg))
            {
                yield return call;
            }
        }
    }

    private static string PagePath(string folder, string page) => $"ui/{folder}/layouts/{page}.json";
}
