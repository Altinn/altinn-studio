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
    internal UpgradeApp App => files;

    private readonly Lazy<IReadOnlyList<LegacyRuleSet>> _sets = new(() => ReadSets(files));
    private readonly Lazy<DataModelResolver> _models = new(() =>
        new DataModelResolver(ReadLayoutSets(files), ReadMetadata(files))
    );

    private static V8LayoutSets? ReadLayoutSets(UpgradeApp app) =>
        app.Read(app.UiPath.Combine(AppPaths.LayoutSetsFileName)) is { } file && file.TryDecodeUtf8(out var decoded)
            ? V8LayoutSets.Parse(decoded.Text, out _)
            : null;

    private static FormsApplicationMetadata? ReadMetadata(UpgradeApp app) =>
        app.Read(app.InApp(AppPaths.ProjectRelative(AppPaths.Metadata))) is { } file
        && file.TryDecodeUtf8(out var decoded)
            ? FormsApplicationMetadata.Parse(decoded.Text)
            : null;

    private readonly Dictionary<string, DataModelTypeResolver?> _types = new(StringComparer.Ordinal);

    public IReadOnlyList<LegacyRuleSet> Sets => _sets.Value;

    public DataModelInfo? Model(string layoutSet) => _models.Value.GetDataModelInfo(layoutSet);

    public DataModelTypeResolver? Types(DataModelInfo model, Action<UpgradeFinding>? warn)
    {
        if (!_types.TryGetValue(model.FullClassRef, out var types))
        {
            var resolver = new DataModelTypeResolver(files, warn);
            types = resolver.LoadDataModelType(model) ? resolver : null;
            _types.Add(model.FullClassRef, types);
        }
        return types;
    }

    private static LegacyRuleSet[] ReadSets(UpgradeApp app)
    {
        var ui = app.UiPath;
        if (!app.DirectoryExists(ui))
            return [];
        return [.. app.EnumerateDirectories(ui).Select(path => new LegacyRuleSet(app, path))];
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

    private readonly UpgradeApp _app;
    private readonly AppFile? _configuration;
    private readonly AppFile? _handler;
    private RuleHandlerParser? _parser;

    public LegacyRuleSet(UpgradeApp app, AppPath folder)
    {
        _app = app;
        Folder = folder;
        EvidenceFolder = app.EvidencePath(folder);
        Name = folder.FileName;
        _configuration = app.Read(folder.Combine(ConfigurationName));
        _handler = app.Read(folder.Combine(HandlerName));
        try
        {
            Rules = ParseConfiguration();
        }
        catch (JsonException)
        {
            Rules = null;
        }
    }

    public AppPath Folder { get; }
    public AppPath EvidenceFolder { get; }
    public string RelativeFolder => EvidenceFolder.Value;
    public UpgradeEvidence Configuration => UpgradeEvidence.File(EvidenceFolder.Combine(ConfigurationName));
    public UpgradeEvidence HandlerFile => UpgradeEvidence.File(EvidenceFolder.Combine(HandlerName));
    public string Name { get; }

    /// <summary>A missing configuration is empty. An unreadable one blocks retirement.</summary>
    public RuleConfigurationData? Rules { get; }

    public RuleHandlerParser? Handler(Action<UpgradeFinding>? warn)
    {
        if (_handler is null)
            return null;
        if (_parser is null)
        {
            _parser = new RuleHandlerParser(diagnostic =>
                warn?.Invoke(
                    UpgradeFinding.Warning(
                        "layouts.handlerInvalid",
                        $"Failed to parse {_app.DisplayPath(_handler.Path)}: {diagnostic}",
                        [HandlerFile]
                    )
                )
            );
            _parser.Parse(ReadText(_handler));
        }
        return _parser;
    }

    public IEnumerable<WorkspaceEdit> DeleteFiles()
    {
        if (Rules is null)
            throw new InvalidOperationException($"Cannot retire unreadable rules in {Name}.");
        if (_configuration is not null)
            yield return _configuration.Delete();
        if (_handler is not null)
            yield return _handler.Delete();
    }

    private RuleConfigurationData ParseConfiguration()
    {
        var text = _configuration is null ? null : ReadText(_configuration);
        if (string.IsNullOrWhiteSpace(text))
            return new();
        return JsonSerializer.Deserialize<RuleConfigurationModel>(text, _json)?.Data ?? new();
    }

    private static string ReadText(AppFile file)
    {
        using var reader = new StreamReader(new MemoryStream(file.Bytes.ToArray(), writable: false));
        return reader.ReadToEnd();
    }
}
