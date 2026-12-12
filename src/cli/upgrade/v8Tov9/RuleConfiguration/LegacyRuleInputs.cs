using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

/// <summary>
/// Conditional expressions, calculations and generated processors consume the same revisions.
/// Never rediscover files during cleanup. Only documents in this snapshot may be retired.
/// </summary>
internal sealed class LegacyRuleInputs(string projectFolder)
{
    private readonly Lazy<IReadOnlyList<LegacyRuleSet>> _sets = new(() => ReadSets(projectFolder));
    private readonly Lazy<DataModelResolver> _models = new(() =>
    {
        var models = new DataModelResolver(projectFolder);
        models.LoadConfiguration();
        return models;
    });
    private readonly Dictionary<string, DataModelTypeResolver?> _types = new(StringComparer.Ordinal);

    public IReadOnlyList<LegacyRuleSet> Sets => _sets.Value;

    public DataModelInfo? Model(string layoutSet) => _models.Value.GetDataModelInfo(layoutSet);

    public DataModelTypeResolver? Types(DataModelInfo model, Action<string>? warn)
    {
        if (!_types.TryGetValue(model.FullClassRef, out var types))
        {
            var resolver = new DataModelTypeResolver(projectFolder, warn);
            types = resolver.LoadDataModelType(model) ? resolver : null;
            _types.Add(model.FullClassRef, types);
        }
        return types;
    }

    private static LegacyRuleSet[] ReadSets(string projectFolder)
    {
        var ui = Path.Combine(projectFolder, "App", "ui");
        if (!Directory.Exists(ui))
            ui = Path.Combine(projectFolder, "ui");
        if (!Directory.Exists(ui))
            return [];
        return
        [
            .. Directory.EnumerateDirectories(ui).Order(StringComparer.Ordinal).Select(path => new LegacyRuleSet(path)),
        ];
    }
}

internal sealed class LegacyRuleSet(string folder)
{
    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string Folder { get; } = folder;
    public string Name { get; } = Path.GetFileName(folder);
    private readonly Document? _configuration = Document.Read(Path.Combine(folder, "RuleConfiguration.json"));
    private readonly Document? _handler = Document.Read(Path.Combine(folder, "RuleHandler.js"));
    private RuleConfigurationData? _rules;
    private RuleHandlerParser? _parser;

    public RuleConfigurationData Rules => _rules ??= ParseConfiguration();

    public RuleHandlerParser? Handler(Action<string>? warn)
    {
        if (_handler is null)
            return null;
        if (_parser is null)
        {
            _parser = new RuleHandlerParser(_handler.Path, warn);
            _parser.Parse(_handler.Text());
        }
        return _parser;
    }

    public IEnumerable<DocumentEdit> Retire()
    {
        if (_configuration is not null)
            yield return new DocumentEdit(_configuration.Path, _configuration.Bytes, null);
        if (_handler is not null)
            yield return new DocumentEdit(_handler.Path, _handler.Bytes, null);
    }

    private RuleConfigurationData ParseConfiguration()
    {
        var text = _configuration?.Text();
        if (string.IsNullOrWhiteSpace(text))
            return new();
        return JsonSerializer.Deserialize<RuleConfigurationModel>(text, _json)?.Data ?? new();
    }

    private sealed record Document(string Path, byte[] Bytes)
    {
        public static Document? Read(string path) => File.Exists(path) ? new(path, File.ReadAllBytes(path)) : null;

        public string Text()
        {
            using var reader = new StreamReader(new MemoryStream(Bytes, writable: false));
            return reader.ReadToEnd();
        }
    }
}
