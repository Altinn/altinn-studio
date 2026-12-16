using System.Globalization;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

/// <summary>
/// What every component bound to a field establishes for calculation conversion: whether a RadioButtons or Dropdown
/// field only accepts numeric strings, or whether a Checkboxes field has a known bounded set of option values.
/// Every control on a field must establish the same guarantee; conflicting or unknown controls leave the field
/// unclassified.
/// </summary>
internal sealed partial class CalculationInputOptions
{
    internal readonly record struct Input(bool Numeric, ValueList<string> Selections);

    private readonly Dictionary<string, Input> _fields = new(StringComparer.Ordinal);

    internal Input ForField(string path) => _fields.GetValueOrDefault(RulePaths.WithoutRowIndices(path));

    internal static CalculationInputOptions Load(
        IReadOnlyList<ReadFile<FormsLayoutDocument>> pages,
        string modelDataType,
        HashSet<string> neededFields,
        Func<string, ValueList<FormsOption>?> optionList
    )
    {
        var result = new CalculationInputOptions();
        if (neededFields.Count == 0)
            return result;

        foreach (var page in pages)
        {
            var parser = new V8LayoutParser(page.Document);
            foreach (var entry in page.Document.Components)
            {
                // A component that cannot be read could bind to any field.
                if (!parser.TryParse(entry, out var component, out _))
                    return new CalculationInputOptions();

                if (
                    component.SimpleBinding is not { } binding
                    || binding.DataType is { } other && other != modelDataType
                )
                    continue;

                var field = RulePaths.WithoutRowIndices(binding.Field);
                if (!neededFields.Contains(field))
                    continue;

                var input = Classify(component, optionList);
                if (result._fields.TryGetValue(field, out var previous) && previous != input)
                    input = default;
                result._fields[field] = input;
            }
        }

        return result;
    }

    private static Input Classify(V8LayoutComponent component, Func<string, ValueList<FormsOption>?> optionList)
    {
        if (
            component is not V8OptionsComponent { RemovedInV9: null or { Mapping: null }, QueryParameters: null } chosen
        )
            return default;

        IReadOnlyList<string?>? values = chosen.Sources switch
        {
            [ComponentOptionSource.Options] when chosen.Options is { } inline =>
            [
                .. inline.Select(option => option.Value),
            ],
            [ComponentOptionSource.OptionsId]
                when chosen.OptionsId is { Length: > 0 } id && optionList(id) is { } fromFile =>
            [
                .. fromFile.Select(option => option.Value),
            ],
            _ => null,
        };

        return component.Type switch
        {
            "RadioButtons" or "Dropdown" => new Input(IsNumeric(values), []),
            "Checkboxes" => new Input(false, CheckboxValues(values)),
            _ => default,
        };
    }

    private static bool IsNumeric(IReadOnlyList<string?>? values) =>
        values is { Count: > 0 }
        && values.All(value =>
            value is not null
            && Number().IsMatch(value)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number)
        );

    // Checkbox UI values contain unique IDs from this list, separated by commas.
    private static ValueList<string> CheckboxValues(IReadOnlyList<string?>? options)
    {
        if (options is not { Count: > 0 and <= 32 })
            return [];
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in options)
        {
            if (
                string.IsNullOrEmpty(value)
                || value.Contains(',', StringComparison.Ordinal)
                || value.ToLowerInvariant() is "null" or "true" or "false"
                || !values.Add(value)
            )
                return [];
        }
        return [.. values.Order(StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"^[-+]?[0-9]*\.?[0-9]+([eE][-+]?[0-9]+)?$")]
    private static partial Regex Number();
}
