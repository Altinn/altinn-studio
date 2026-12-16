using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.RuleFunctions;

internal sealed record HandlerScript(AppPath Path, RuleHandler? Read, string? Error);

internal sealed class RuleInputs(ValueList<RawSource> handlers, ValueList<RawSource> optionFiles)
{
    private readonly Dictionary<AppPath, RawSource> _handlers = handlers.ToDictionary(file => file.Path);
    public Func<string, ValueList<FormsOption>?> OptionList { get; } = Options(optionFiles);
    public IEnumerable<AppPath> HandlerPaths => _handlers.Keys;

    public HandlerScript? Handler(AppPath path)
    {
        if (!_handlers.TryGetValue(path, out var raw))
            return null;
        if (!TextContent.TryDecode(raw.Bytes.Span, out var script))
            return new(path, null, null);
        return new(path, RuleHandler.Read(script.Value, out var error), error);
    }

    // The data type each layout set fills in, and the class of its data model, by the id of the layout set.
    internal static Dictionary<string, (string DataType, string? ClassRef)> DataTypes(
        ReadFile<FormsLayoutSetsDocument>? layoutSets,
        ReadFile<FormsApplicationMetadataDocument>? metadata
    )
    {
        var classes = new Dictionary<string, List<string?>>(StringComparer.Ordinal);
        if (metadata is not null)
        {
            var parser = new V8ApplicationMetadataParser(metadata.Document);
            foreach (var entry in metadata.Document.DataTypes)
            {
                if (parser.TryParse(entry, out var dataType, out _))
                {
                    if (!classes.TryGetValue(dataType.Id, out var found))
                    {
                        found = [];
                        classes.Add(dataType.Id, found);
                    }
                    found.Add(dataType.ClassRef);
                }
            }
        }

        var sets = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        if (layoutSets is null)
            return sets;
        var setParser = new V8LayoutSetsParser(layoutSets.Document);
        foreach (var entry in layoutSets.Document.Sets)
        {
            // The app frontend takes the first layout set with an id.
            if (
                setParser.TryParse(entry, out var set, out _)
                && set.DataType is { Length: > 0 } dataType
                && !sets.ContainsKey(set.Id)
            )
                sets.Add(set.Id, (dataType, classes.GetValueOrDefault(dataType) is [var classRef] ? classRef : null));
        }
        return sets;
    }

    public static ValueList<FormsOption>? OptionsOf(
        V8OptionsComponent chosen,
        Func<string, ValueList<FormsOption>?> optionList
    ) =>
        chosen.Sources switch
        {
            [ComponentOptionSource.Options] => chosen.Options,
            [ComponentOptionSource.OptionsId] when chosen.OptionsId is { Length: > 0 } id => optionList(id),
            _ => null,
        };

    private static Func<string, ValueList<FormsOption>?> Options(ValueList<RawSource> files)
    {
        var raw = files
            .Where(file => file.Path.FileName.EndsWith(".json", StringComparison.Ordinal))
            .ToDictionary(file => file.Path.FileName[..^5], StringComparer.Ordinal);
        var parsed = new Dictionary<string, ValueList<FormsOption>?>(StringComparer.Ordinal);
        return id =>
        {
            if (id.Length == 0 || !raw.TryGetValue(id, out var file))
                return null;
            if (!parsed.TryGetValue(id, out var options))
            {
                options = FormsOptionsParser.TryParse(file.Bytes.Span, out var list) ? list : null;
                parsed.Add(id, options);
            }
            return options;
        };
    }
}
