using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Finds the labels of chosen options.</summary>
internal sealed partial class OptionLabels(
    IAppOptionsService options,
    PrintExpressions expressions,
    PrintTexts texts,
    ILogger<OptionLabels> logger
)
{
    /// <summary>What the app saves when the user chooses an option whose value is null.</summary>
    private const string NullValue = "null";

    private readonly Dictionary<string, List<AppOption>?> _codeLists = new(StringComparer.Ordinal);
    private readonly HashSet<(string OptionsId, string? ComponentId)> _loggedLists = [];
    private readonly HashSet<string?> _loggedChoices = [];

    /// <summary>What the stored value is the choice of.</summary>
    public async Task<ChosenOption> Find(string value, OptionsSettings settings, ComponentContext context)
    {
        IEnumerable<Option> all = await GetAll(settings, context);
        if (all.FirstOrDefault(option => option.Value == value) is not { } chosen)
        {
            return new ChosenOption(value, Label: null) { IsUnknown = true };
        }

        return await IsOffered(chosen, settings)
            ? new ChosenOption(value, await GetLabel(chosen))
            : new ChosenOption(value, Label: null) { IsFilteredOut = true };
    }

    /// <summary>Tells the app's developer, once for each component, that a stored value is printed without a label.</summary>
    public void LogUnknownChoice(ComponentContext context)
    {
        string? id = context.Component?.Id;
        if (_loggedChoices.Add(id))
        {
            logger.LogWarning(
                "The PDF shows the stored value of a choice in component {altinn.layout.component.id}, since it is not among the options",
                id
            );
        }
    }

    /// <summary>Every option that the component offers, in the order that it has them.</summary>
    public async Task<List<(string Value, string Label)>> GetOffered(OptionsSettings settings, ComponentContext context)
    {
        List<(string Value, string Label)> offered = [];
        foreach (Option option in (await GetAll(settings, context)).DistinctBy(option => option.Value))
        {
            if (await IsOffered(option, settings))
            {
                offered.Add((option.Value, await GetLabel(option) ?? ""));
            }
        }

        var byLabel = StringComparer.Create(
            CultureInfo.GetCultureInfo(texts.Language),
            CompareOptions.IgnoreCase | CompareOptions.NumericOrdering
        );
        return settings.SortOrder switch
        {
            "asc" => [.. offered.OrderBy(option => option.Label, byLabel)],
            "desc" => [.. offered.OrderByDescending(option => option.Label, byLabel)],
            _ => offered,
        };
    }

    /// <summary>The label of each value in the code list, or null when the app has no such code list.</summary>
    public async Task<IReadOnlyDictionary<string, string>?> GetCodeList(string optionsId, ComponentContext context) =>
        (await GetCodeList(optionsId, await GetParameters(queryParameters: null, context), context))
            ?.DistinctBy(option => option.Value ?? NullValue)
            .ToDictionary(option => option.Value ?? NullValue, option => option.Label, StringComparer.Ordinal);

    /// <summary>What to ask a code list or a data list with, which is the same as the app's own requests have.</summary>
    public async Task<Dictionary<string, string>> GetParameters(
        IReadOnlyDictionary<string, Expression>? queryParameters,
        ComponentContext context
    )
    {
        Dictionary<string, string> parameters = new(StringComparer.Ordinal) { ["language"] = texts.Language };
        foreach ((string name, Expression expression) in queryParameters ?? new Dictionary<string, Expression>())
        {
            // ! An empty parameter is null to the app's code when it is asked through the API, although the type denies it
            parameters[name] = (await expressions.GetText(expression, context))!;
        }

        return parameters;
    }

    /// <param name="Value">What the form data has when the option is chosen.</param>
    /// <param name="Label">A text, or the key of one.</param>
    /// <param name="Context">Where the option is: the component, or a row that it is made from.</param>
    private sealed record Option(string Value, Expression Label, ComponentContext Context);

    private async Task<IEnumerable<Option>> GetAll(OptionsSettings settings, ComponentContext context)
    {
        if (settings.Source is { } source)
        {
            return await GetFromRows(source, context);
        }

        if (!string.IsNullOrEmpty(settings.OptionsId))
        {
            Dictionary<string, string> parameters = await GetParameters(settings.QueryParameters, context);
            List<AppOption>? codeList = await GetCodeList(settings.OptionsId, parameters, context);
            return codeList?.Select(option => new Option(
                    option.Value ?? NullValue,
                    new Expression(option.Label),
                    context
                )) ?? [];
        }

        return settings.Options?.Select(option => new Option(
                option.Value.ValueKind is JsonValueKind.Null
                    ? NullValue
                    : ExpressionValue.FromObject(option.Value).ToStringForText() ?? "",
                new Expression(option.Label),
                context
            ))
            ?? [];
    }

    /// <summary>Whether the user can choose the option, which is so unless the filter says otherwise.</summary>
    private async Task<bool> IsOffered(Option option, OptionsSettings settings)
    {
        if (settings.OptionFilter is not { } filter)
        {
            return true;
        }

        ExpressionValue isOffered = await expressions.Evaluate(FillIn(filter, option), option.Context);
        return isOffered.ValueKind is JsonValueKind.Null || isOffered.ToBoolLoose() is true;
    }

    /// <summary>The filter with what it asks about the option, as only option filters have the "value" function.</summary>
    private static Expression FillIn(Expression filter, Option option)
    {
        if (filter.IsLiteralValue)
        {
            return filter;
        }

        if (filter.Function is ExpressionFunction.INVALID && filter.Args[0].ValueUnion.ToStringForText() == "value")
        {
            bool isAboutLabel = filter.Args is [_, var key] && key.ValueUnion.ToStringForText() == "label";
            return isAboutLabel ? option.Label : new Expression(option.Value);
        }

        return new Expression(filter.Function, [.. filter.Args.Select(argument => FillIn(argument, option))]);
    }

    private async Task<string?> GetLabel(Option option)
    {
        string? key = await expressions.GetText(option.Label, option.Context);
        string? label = await texts.Translate(key, option.Context);
        return string.IsNullOrWhiteSpace(label) ? null : label;
    }

    private async Task<List<AppOption>?> GetCodeList(
        string optionsId,
        Dictionary<string, string> parameters,
        ComponentContext context
    )
    {
        string key = string.Join(
            '&',
            [optionsId, .. parameters.Select(parameter => $"{parameter.Key}={parameter.Value}")]
        );
        if (!_codeLists.TryGetValue(key, out List<AppOption>? codeList))
        {
            codeList = await Ask(optionsId, parameters, context);
            _codeLists.Add(key, codeList);
        }

        string? id = context.Component?.Id;
        if (codeList is null or [] && _loggedLists.Add((optionsId, id)))
        {
            logger.LogWarning(
                "The PDF found no options in {altinn.options.id} for component {altinn.layout.component.id}",
                optionsId,
                id
            );
        }

        return codeList;
    }

    private async Task<List<AppOption>?> Ask(
        string optionsId,
        Dictionary<string, string> parameters,
        ComponentContext context
    )
    {
        try
        {
            var instance = new InstanceIdentifier(context.DataAccessor.Instance);
            AppOptions? found = options.IsInstanceAppOptionsProviderRegistered(optionsId)
                ? await options.GetOptions(instance, optionsId, texts.Language, parameters)
                : await options.GetOptions(optionsId, texts.Language, parameters);
            return found?.Options;
        }
        catch (Exception exception) when (!ServiceFailures.StopsPdf(exception))
        {
            // The app shows the values themselves when its own code fails
            logger.LogWarning(exception, "The PDF lacks the texts of options {altinn.options.id}", optionsId);
            _loggedLists.Add((optionsId, context.Component?.Id));
            return null;
        }
    }

    private static async Task<IEnumerable<Option>> GetFromRows(OptionsSourceSettings source, ComponentContext context)
    {
        // The paths point out the row with an index of their own, which the row's context already has
        var group = new ModelBinding { Field = RowIndex().Replace(source.Group, ""), DataType = source.DataType };
        ModelBinding value = group with { Field = RowIndex().Replace(source.Value, "") };
        List<Option> options = [];
        foreach (ComponentContext row in await ComponentValues.GetRows(group, context))
        {
            options.Add(new Option(await ComponentValues.Get(value, row) ?? "", source.Label, row));
        }

        return options;
    }

    [GeneratedRegex(@"\[\{\d+\}\]")]
    private static partial Regex RowIndex();
}

/// <param name="Value">What is stored.</param>
/// <param name="Label">The option's label, or null when it has none.</param>
internal sealed record ChosenOption(string Value, string? Label)
{
    /// <summary>Whether the value is not among the options.</summary>
    public bool IsUnknown { get; init; }

    /// <summary>Whether the app's filter leaves out the option.</summary>
    public bool IsFilteredOut { get; init; }
}
