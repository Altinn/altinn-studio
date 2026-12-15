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
        app.Read(app.UiPath.Combine(AppPaths.LayoutSetsFileName)) is { } file && file.TryAsText(out var doc)
            ? V8LayoutSets.Parse(doc.Text, out _)
            : null;

    private static FormsApplicationMetadata? ReadMetadata(UpgradeApp app) =>
        app.Read(app.InApp(AppPaths.ProjectRelative(AppPaths.Metadata))) is { } file && file.TryAsText(out var doc)
            ? FormsApplicationMetadata.Parse(doc.Text)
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

    private static readonly JsonDocumentOptions _documentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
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
        if (_configuration is null)
            return new();
        if (!_configuration.TryAsText(out var doc))
            throw new JsonException("RuleConfiguration.json is not valid UTF-8.");
        if (string.IsNullOrWhiteSpace(doc.Text))
            return new();
        using var parsed = JsonDocument.Parse(doc.Text, _documentOptions);
        EnsureUniqueKnownProperties(parsed.RootElement);
        return parsed.Deserialize<RuleConfigurationModel>(UpgradeJson.CaseInsensitiveRead)?.Data ?? new();
    }

    private static void EnsureUniqueKnownProperties(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return;
        var data = UniqueProperty(root, "data");
        if (data is not { ValueKind: JsonValueKind.Object })
            return;
        if (UniqueProperty(data.Value, "ruleConnection") is { ValueKind: JsonValueKind.Object } connections)
        {
            foreach (var rule in connections.EnumerateObject())
                EnsureUniqueObjectProperties(rule.Value, "selectedFunction", "inputParams", "outParams");
        }
        if (UniqueProperty(data.Value, "conditionalRendering") is { ValueKind: JsonValueKind.Object } conditionals)
        {
            foreach (var rule in conditionals.EnumerateObject())
            {
                EnsureUniqueObjectProperties(
                    rule.Value,
                    "selectedFunction",
                    "inputParams",
                    "selectedAction",
                    "selectedFields",
                    "repeatingGroup"
                );
                if (UniqueProperty(rule.Value, "repeatingGroup") is { ValueKind: JsonValueKind.Object } group)
                    EnsureUniqueObjectProperties(group, "groupId", "childGroupId");
            }
        }
    }

    private static JsonElement? UniqueProperty(JsonElement obj, string name)
    {
        JsonElement? found = null;
        foreach (var property in obj.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (found is not null)
                throw new JsonException($"Duplicate property '{name}'.");
            found = property.Value;
        }
        return found;
    }

    private static void EnsureUniqueObjectProperties(JsonElement obj, params ReadOnlySpan<string> names)
    {
        if (obj.ValueKind != JsonValueKind.Object)
            return;
        foreach (var name in names)
            _ = UniqueProperty(obj, name);
    }

    private static string ReadText(AppFile file) =>
        file.TryAsText(out var doc) ? doc.Text : RawTextBytes.DecodeLossyUtf8(RawTextBytes.StripBom(file.Bytes.Span));
}
