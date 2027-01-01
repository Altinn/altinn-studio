using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Expressions;

// The functions that only make sense where the app is shown to someone
public static partial class ExpressionEvaluator
{
    private static async Task<ExpressionValue> OptionLabel(
        ExpressionValue[] args,
        ComponentContext context,
        LayoutEvaluatorState state
    )
    {
        if (args is not [{ ValueKind: JsonValueKind.String, String: var optionsId }, var value])
        {
            throw new ExpressionEvaluatorTypeErrorException(
                "Expected an options id and a value",
                ExpressionFunction.optionLabel,
                args
            );
        }

        // A field without an answer is not the choice that has null or an empty text as its value
        if (value.ToStringForText() is not { } chosen)
        {
            return ExpressionValue.Null;
        }

        IReadOnlyDictionary<string, string> codeList =
            await GetPresentation(state, ExpressionFunction.optionLabel).GetCodeList(optionsId, context)
            ?? throw new ExpressionEvaluatorTypeErrorException(
                "Could not find the options",
                details: $"Could not find options with id \"{optionsId}\""
            );
        return codeList.TryGetValue(chosen, out string? label)
            ? await state.TranslateText(label, context)
            : ExpressionValue.Null;
    }

    private static async Task<ExpressionValue> DisplayValue(
        ExpressionValue[] args,
        ComponentContext context,
        LayoutEvaluatorState state
    )
    {
        ComponentContext component = await FindComponent(args, ExpressionFunction.displayValue, context, state);
        IPresentationDataSources presentation = GetPresentation(state, ExpressionFunction.displayValue);
        if (await component.IsHidden(evaluateRemoveWhenHidden: false))
        {
            return ExpressionValue.Null;
        }

        return await presentation.GetDisplayValue(component)
            ?? throw new ExpressionEvaluatorTypeErrorException(
                $"Component of type '{component.Component?.Type}' does not have a displayValue"
            );
    }

    private static async Task<ExpressionValue> ExternalApi(ExpressionValue[] args, LayoutEvaluatorState state)
    {
        if (args is not [{ ValueKind: JsonValueKind.String, String: var externalApiId }, var path])
        {
            throw new ExpressionEvaluatorTypeErrorException(
                "Expected an external API id",
                ExpressionFunction.externalApi,
                args
            );
        }

        if (path.ToStringForText() is not { Length: > 0 } steps)
        {
            return ExpressionValue.Null;
        }

        JsonElement? found = await GetPresentation(state, ExpressionFunction.externalApi)
            .GetExternalApiData(externalApiId);
        foreach (string step in steps.Split(['.', '[', ']'], StringSplitOptions.RemoveEmptyEntries))
        {
            found = Take(found, step);
        }

        return found switch
        {
            { ValueKind: JsonValueKind.String } text => text.GetString() is { Length: > 0 } value ? value : null,
            { ValueKind: JsonValueKind.True } => "true",
            { ValueKind: JsonValueKind.Number } number when number.GetDouble() != 0 => number.GetRawText(),
            _ => ExpressionValue.Null,
        };
    }

    private static JsonElement? Take(JsonElement? from, string step) =>
        from switch
        {
            { ValueKind: JsonValueKind.Object } properties when properties.TryGetProperty(step, out var value) => value,
            { ValueKind: JsonValueKind.Array } items
                when int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                    && index < items.GetArrayLength() => items[index],
            _ => null,
        };

    private static async Task<ExpressionValue> AuthContext(ExpressionValue[] args, LayoutEvaluatorState state)
    {
        if (args is not [{ ValueKind: JsonValueKind.String, String: var action }])
        {
            throw new ExpressionEvaluatorTypeErrorException(
                "Auth context property key cannot be null",
                ExpressionFunction.authContext,
                args
            );
        }

        IReadOnlyDictionary<string, bool> permissions = await GetPresentation(state, ExpressionFunction.authContext)
            .GetPermissions();
        return permissions.TryGetValue(action, out bool isAllowed)
            ? isAllowed
            : throw new ExpressionEvaluatorTypeErrorException(
                $"Unknown Auth context property for task {GetCurrentTaskId(state)} "
                    + $"(allowed keys are {{{string.Join(", ", permissions.Keys)}}})",
                details: $"Unknown Auth context property {action} for task {GetCurrentTaskId(state)}"
            );
    }

    private static ExpressionValue LinkToPage(
        ExpressionValue[] args,
        ComponentContext context,
        LayoutEvaluatorState state
    )
    {
        if (
            !TryGetLink(args, ExpressionFunction.linkToPage, out string? text, out string? pageId, out bool hasBackLink)
        )
        {
            return ExpressionValue.Null;
        }

        string? backTo = hasBackLink && context.Component?.PageId != pageId ? context.Component?.PageId : null;
        string query = backTo is null ? "" : $"?backToPage={Uri.EscapeDataString(backTo)}";
        return $"<a href=\"{GetPageAddress(pageId, state)}{query}\" data-link-type=\"LinkToPotentialPage\">{text}</a>";
    }

    private static async Task<ExpressionValue> LinkToComponent(
        ExpressionValue[] args,
        ComponentContext context,
        LayoutEvaluatorState state
    )
    {
        if (
            !TryGetLink(
                args,
                ExpressionFunction.linkToComponent,
                out string? text,
                out string? id,
                out bool hasBackLink
            )
        )
        {
            return ExpressionValue.Null;
        }

        ComponentContext target = await FindComponent([id], ExpressionFunction.linkToComponent, context, state);
        string pageId = target.Component?.PageId ?? "";
        string indexedId = string.Join('-', [id, .. target.RowIndices ?? []]);
        string? backTo = hasBackLink && context.Component?.PageId != pageId ? context.Component?.PageId : null;
        string query =
            $"?focusComponentId={Uri.EscapeDataString(indexedId)}"
            + (backTo is null ? "" : $"&backToPage={Uri.EscapeDataString(backTo)}");
        return $"<a href=\"{GetPageAddress(pageId, state)}{query}\" data-link-type=\"LinkToPotentialNode\">{text}</a>";
    }

    private static bool TryGetLink(
        ExpressionValue[] args,
        ExpressionFunction function,
        [NotNullWhen(true)] out string? text,
        [NotNullWhen(true)] out string? target,
        out bool hasBackLink
    )
    {
        if (args is not [_, _] and not [_, _, _])
        {
            throw new ExpressionEvaluatorTypeErrorException("Expected 2-3 argument(s)", function, args);
        }

        text = args[0].ToStringForText();
        target = args[1].ToStringForText();
        hasBackLink = args is [_, _, var isWanted] && isWanted.ToBoolLoose() is true;
        return text is not null && target is not null;
    }

    private static string GetPageAddress(string pageId, LayoutEvaluatorState state) =>
        GetCurrentTaskId(state) is { } taskId && !string.IsNullOrEmpty(state.Instance.Id)
            ? $"/instance/{state.Instance.Id}/{taskId}/{pageId}"
            : $"/{pageId}";

    private static string? GetCurrentTaskId(LayoutEvaluatorState state) =>
        state.Instance.Process?.CurrentTask?.ElementId;

    private static async Task<ComponentContext> FindComponent(
        ExpressionValue[] args,
        ExpressionFunction function,
        ComponentContext context,
        LayoutEvaluatorState state
    )
    {
        if (args is not [{ ValueKind: JsonValueKind.String, String: var componentId }])
        {
            throw new ExpressionEvaluatorTypeErrorException("Cannot lookup component null", function, args);
        }

        return await state.GetComponentContext(componentId, context)
            ?? throw new ExpressionEvaluatorTypeErrorException(
                "Unable to find the component",
                details: $"Unable to find component with identifier {componentId}"
            );
    }

    private static IPresentationDataSources GetPresentation(LayoutEvaluatorState state, ExpressionFunction function) =>
        state.Presentation
        ?? throw new ExpressionEvaluatorTypeErrorException(
            $"Function {function} is only available where the app is shown to someone, as in a PDF"
        );
}
