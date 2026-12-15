using System.Globalization;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;

/// <summary>
/// Every control on a field must establish the same guarantee. Two numeric lists can have
/// different values. Expanding a checkbox calculation requires the exact same bounded set.
/// An unknown or conflicting declaration leaves the input unclassified.
/// </summary>
internal sealed partial class CalculationInputOptions
{
    internal readonly record struct Input(bool Numeric, ValueList<string> Selections);

    private readonly Dictionary<string, Input> _fields = new(StringComparer.Ordinal);

    internal Input ForField(string path) => _fields.GetValueOrDefault(LegacyRulePath.WithoutRowIndices(path));

    internal static CalculationInputOptions Load(RuleLayoutReader reader, AppPath layoutFolder, string model)
    {
        var result = new CalculationInputOptions();
        var layouts = layoutFolder.Combine(AppPaths.LayoutsFolderName);
        if (!reader.App.DirectoryExists(layouts))
            return result;
        foreach (var path in reader.App.EnumerateFiles(layouts, "*.json", recursive: false, skipBuildOutput: false))
        {
            if (reader.App.Read(path) is not { } file)
                continue;
            using var stream = new StreamReader(new MemoryStream(file.Bytes.ToArray(), writable: false));
            if (reader.ReadPage(stream.ReadToEnd()) is not { } bindings)
                return new CalculationInputOptions();

            foreach (var binding in bindings)
            {
                if (!binding.BindsToDefaultModel(model))
                    continue;
                var field = LegacyRulePath.WithoutRowIndices(binding.Field);
                var input = Classify(reader, binding);
                if (result._fields.TryGetValue(field, out var previous) && previous != input)
                    input = default;
                result._fields[field] = input;
            }
        }
        return result;
    }

    private static Input Classify(RuleLayoutReader reader, LayoutBinding binding)
    {
        if (binding.QueryParameters != LayoutQueryParameters.Absent)
            return default;

        return binding.ComponentType switch
        {
            "RadioButtons" or "Dropdown" => new Input(IsNumeric(reader.ReadOptions(binding.Options)), []),
            "Checkboxes" => new Input(false, CheckboxValues(reader.ReadOptions(binding.Options))),
            _ => default,
        };
    }

    private static bool IsNumeric(LayoutOptionValues? options) =>
        options is { ItemCount: > 0, IsComplete: true }
        && options.ObjectValues.All(value =>
            value is not null
            && Number().IsMatch(value)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number)
        );

    // Checkbox UI values contain unique IDs from this list, separated by commas.
    // Existing persisted values containing unknown or duplicate IDs need manual cleanup.
    private static ValueList<string> CheckboxValues(LayoutOptionValues? options)
    {
        if (options is not { ItemCount: > 0 and <= 32, IsComplete: true })
            return [];
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in options.ObjectValues)
        {
            if (
                string.IsNullOrEmpty(value)
                || value.Contains(',')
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
