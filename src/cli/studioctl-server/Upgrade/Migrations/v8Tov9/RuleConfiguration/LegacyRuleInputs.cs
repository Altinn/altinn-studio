using System.Text.Json;
using Altinn.Studio.Cli.Upgrade.v8Tov9.LayoutSetsMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

/// <summary>
/// Conditional expressions, calculations and generated processors consume the same revisions.
/// Never rediscover files during cleanup. Only documents in this snapshot may be retired.
/// </summary>
internal sealed class LegacyRuleInputs(UpgradeApp files)
{
    internal string Root => files.Root;

    private readonly Lazy<IReadOnlyList<LegacyRuleSet>> _sets = new(() => ReadSets(files.Root));
    private readonly Lazy<DataModelResolver> _models = new(() =>
        new DataModelResolver(ReadLayoutSets(files.Root), ReadMetadata(files))
    );

    private static V8LayoutSets? ReadLayoutSets(string root)
    {
        var file = Path.Combine(UpgradeApp.UiDirectory(root), AppPaths.LayoutSetsFileName);
        return File.Exists(file) && AppFileText.TryDecode(File.ReadAllBytes(file), out var text, out _)
            ? V8LayoutSets.Parse(text, out _)
            : null;
    }

    private static FormsApplicationMetadata? ReadMetadata(UpgradeApp app) =>
        app.Read(AppPaths.Metadata) is { } file && file.TryDecodeUtf8(out var decoded)
            ? FormsApplicationMetadata.Parse(decoded.Text)
            : null;

    private readonly Dictionary<string, DataModelTypeResolver?> _types = new(StringComparer.Ordinal);

    public IReadOnlyList<LegacyRuleSet> Sets => _sets.Value;

    public DataModelInfo? Model(string layoutSet) => _models.Value.GetDataModelInfo(layoutSet);

    public DataModelTypeResolver? Types(DataModelInfo model, Action<UpgradeFinding>? warn)
    {
        if (!_types.TryGetValue(model.FullClassRef, out var types))
        {
            var resolver = new DataModelTypeResolver(files.Root, warn);
            types = resolver.LoadDataModelType(model) ? resolver : null;
            _types.Add(model.FullClassRef, types);
        }
        return types;
    }

    private static LegacyRuleSet[] ReadSets(string projectFolder)
    {
        var ui = UpgradeApp.UiDirectory(projectFolder);
        if (!Directory.Exists(ui))
            return [];
        return
        [
            .. Directory
                .EnumerateDirectories(ui)
                .Order(StringComparer.Ordinal)
                .Select(path => new LegacyRuleSet(projectFolder, path)),
        ];
    }
}

internal sealed class LegacyRuleSet
{
    internal const string ConfigurationName = "RuleConfiguration.json";
    internal const string HandlerName = "RuleHandler.js";

    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
    };

    private readonly string _projectFolder;
    private readonly Document? _configuration;
    private readonly Document? _handler;
    private RuleHandlerParser? _parser;

    public LegacyRuleSet(string projectFolder, string folder)
    {
        _projectFolder = projectFolder;
        Folder = folder;
        RelativeFolder = UpgradeEvidence.Relative(projectFolder, folder);
        Name = Path.GetFileName(folder);
        _configuration = Document.Read(Path.Combine(folder, ConfigurationName));
        _handler = Document.Read(Path.Combine(folder, HandlerName));
        try
        {
            Rules = ParseConfiguration();
        }
        catch (JsonException)
        {
            Rules = null;
        }
    }

    public string Folder { get; }
    public string RelativeFolder { get; }
    public UpgradeEvidence Configuration => UpgradeEvidence.File($"{RelativeFolder}/{ConfigurationName}");
    public UpgradeEvidence HandlerFile => UpgradeEvidence.File($"{RelativeFolder}/{HandlerName}");
    public string Name { get; }

    /// <summary>A missing configuration is empty. An unreadable one blocks retirement.</summary>
    public RuleConfigurationData? Rules { get; }

    public RuleHandlerParser? Handler(Action<UpgradeFinding>? warn)
    {
        if (_handler is null)
            return null;
        if (_parser is null)
        {
            _parser = new RuleHandlerParser(
                _handler.Path,
                diagnostic =>
                    warn?.Invoke(
                        UpgradeFinding.Warning(
                            "layouts.handlerInvalid",
                            $"Failed to parse {Path.Join(_projectFolder, HandlerFile.Path.Replace('/', Path.DirectorySeparatorChar))}: {diagnostic}",
                            [HandlerFile]
                        )
                    )
            );
            _parser.Parse(_handler.Text());
        }
        return _parser;
    }

    /// <summary>
    /// The data processing rules the v8 frontend never applied, by rule ID, with the reason.
    /// </summary>
    public IReadOnlyDictionary<string, string> NeverAppliedDataRules(Action<UpgradeFinding>? warn)
    {
        var handler = Handler(warn);
        var rules = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, rule) in Rules?.RuleConnection ?? [])
        {
            if (!(rule.InputParams ?? []).Values.Any(input => !string.IsNullOrEmpty(input)))
                rules.Add(id, "it has no mapped inputs");
            else if (string.IsNullOrEmpty(rule.OutParams?.GetValueOrDefault("outParam0")))
                rules.Add(id, "it has no mapped output");
            else if (handler?.LacksDataProcessingFunction(rule.SelectedFunction ?? "") == true)
                rules.Add(id, $"{HandlerName} does not define '{rule.SelectedFunction}'");
        }
        return rules;
    }

    /// <summary>
    /// The warning that names a rule the v8 frontend never applied, and why, so that dropping it is not silent.
    /// </summary>
    public UpgradeFinding DroppedRule(
        string code,
        string kind,
        string ruleId,
        string reason,
        params UpgradeEvidence[] evidence
    ) =>
        UpgradeFinding.Warning(
            code,
            $"Layout set '{Name}': dropped {kind} rule '{ruleId}' because {reason}, so v8 never applied it.",
            [Configuration, .. evidence]
        );

    public IEnumerable<WorkspaceEdit> DeleteFiles()
    {
        if (Rules is null)
            throw new InvalidOperationException($"Cannot retire unreadable rules in {Name}.");
        if (_configuration is not null)
            yield return WorkspaceEdit.Delete(_configuration.Path, _configuration.Bytes);
        if (_handler is not null)
            yield return WorkspaceEdit.Delete(_handler.Path, _handler.Bytes);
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
