using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.CalculationExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.ConditionalRenderingRules;

/// <summary>
/// Supplies the model types and fixed option domains needed to preserve JavaScript coercion.
/// </summary>
internal sealed class ConditionalRuleInputMetadata
{
    private readonly DataModelTypeResolver? _types;
    private readonly CalculationSchema? _schema;
    private readonly Dictionary<string, IReadOnlyList<string>> _options = new(StringComparer.Ordinal);

    public ConditionalRuleInputMetadata(
        LegacyRuleInputs inputs,
        string setName,
        RuleLayoutReader reader,
        IEnumerable<string> originalPages,
        Action<UpgradeFinding>? warn = null
    )
    {
        var projectFolder = inputs.Root;
        string? modelDataType = null;
        if (inputs.Model(setName) is { } model)
        {
            modelDataType = model.DataType;
            if (!model.DataType.Contains('/') && !model.DataType.Contains('\\'))
                _schema = CalculationSchema.Load(projectFolder, model.DataType);
            _types = inputs.Types(model, warn);
        }
        var unsafeFields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in originalPages)
        {
            if (reader.ReadPage(page) is not { } bindings)
            {
                _options.Clear();
                return;
            }
            foreach (var binding in bindings)
            {
                if (!binding.BindsToDefaultModel(modelDataType))
                    continue;
                var field = LegacyRulePath.ConditionalField(binding.Field);
                var values = ReadOptions(reader, binding)?.ObjectValues;
                if (
                    binding.ComponentType is not ("RadioButtons" or "Dropdown" or "Checkboxes")
                    || values is not { Count: > 0 } items
                    || items.Contains(null)
                )
                {
                    unsafeFields.Add(field);
                    continue;
                }
                var existing = _options.GetValueOrDefault(field) ?? [];
                _options[field] = existing.Concat(items.OfType<string>()).Distinct(StringComparer.Ordinal).ToList();
            }
        }
        foreach (var field in unsafeFields)
            _options.Remove(field);
    }

    public Dictionary<string, string> GetTypes(IReadOnlyDictionary<string, string> inputParams)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, path) in inputParams)
        {
            var field = LegacyRulePath.ConditionalField(path);
            var type = _types?.ResolveType(field)?.TrimEnd('?') switch
            {
                "string" => "string",
                "bool" => "boolean",
                "byte"
                or "sbyte"
                or "short"
                or "ushort"
                or "int"
                or "uint"
                or "long"
                or "ulong"
                or "float"
                or "double"
                or "decimal" => "number",
                _ => _schema?.GetScalarType(field),
            };
            if (type != null)
                result[name] = type;
        }
        return result;
    }

    public Dictionary<string, IReadOnlyList<string>> GetOptions(IReadOnlyDictionary<string, string> inputParams)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (name, path) in inputParams)
            if (_options.TryGetValue(LegacyRulePath.ConditionalField(path), out var values))
                result.Add(name, values);
        return result;
    }

    // The frontend ignores query parameters for inline lists. For an options ID it can
    // fetch a different response if the query contains any parameters.
    private static LayoutOptionValues? ReadOptions(RuleLayoutReader reader, LayoutBinding binding)
    {
        if (
            binding.Options is LayoutOptionSource.ById(var id)
            && (id is "" or "." or ".." || binding.QueryParameters == LayoutQueryParameters.Supplied)
        )
            return null;
        return reader.ReadOptions(binding.Options);
    }
}
