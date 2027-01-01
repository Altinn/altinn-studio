using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text.Json;
using Altinn.App.Core.Features.Bootstrap;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Reads the layouts of each UI folder once for each version of the app's files. All PDFs share what is read, so it says
/// nothing about an instance, a user or a language.
/// </summary>
internal sealed class PrintLayouts(IAppResources resources, AppFilesAccessor appFiles)
{
    private volatile CachedLayouts? _cached;

    public FolderLayouts Get(string folder)
    {
        // Read before the layouts: if the files are reloaded in between, the layouts are cached for the old snapshot and
        // read again
        AppFiles files = appFiles.Current;
        CachedLayouts? cached = _cached;
        if (cached is null || !ReferenceEquals(cached.Source, files))
        {
            _cached = cached = new CachedLayouts(files, new(StringComparer.Ordinal));
        }

        return cached.ByFolder.GetOrAdd(folder, name => new FolderLayouts(resources.GetLayoutsInFolder(name)));
    }

    private sealed record CachedLayouts(AppFiles Source, ConcurrentDictionary<string, FolderLayouts> ByFolder);
}

/// <summary>
/// The layouts in a UI folder. Each part is worked out when a PDF needs it, so that a mistake only stops the PDFs that it
/// matters to, and is found again by the next one.
/// </summary>
internal sealed class FolderLayouts(string json)
{
    private readonly JsonElement _layouts = JsonElement.Parse(json, AppFileJson.DocumentOptions);
    private readonly ConcurrentDictionary<string, FrozenSet<string>> _dataTypes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Id, string Type, Type Settings), object> _settings = [];
    private Dictionary<string, JsonElement>? _components;

    public IEnumerable<JsonProperty> Pages => _layouts.EnumerateObject();

    /// <summary>The data types that the layouts refer to, and the default one.</summary>
    public FrozenSet<string> GetDataTypes(string defaultType) =>
        _dataTypes.GetOrAdd(
            defaultType,
            type => LayoutAnalysisService.GetReferencedDataTypes(_layouts, type).ToFrozenSet()
        );

    public bool HasComponent(string componentId) => GetComponents().ContainsKey(componentId);

    /// <exception cref="JsonException">When one of the settings cannot be read.</exception>
    public T GetSettings<T>(BaseComponent component)
        where T : class =>
        (T)
            _settings.GetOrAdd(
                (component.Id, component.Type, typeof(T)),
                key => ComponentSettings.Read(GetComponents()[key.Id], key.Type, key.Settings)
            );

    /// <summary>The components on all of the pages by ID. Users see only the first of two with the same ID.</summary>
    private Dictionary<string, JsonElement> GetComponents()
    {
        // Not thread safe, but reading them twice gives the same result
        if (_components is null)
        {
            Dictionary<string, JsonElement> components = new(StringComparer.Ordinal);
            foreach (JsonProperty page in Pages)
            {
                foreach (JsonElement component in page.Value.GetProperty("data").GetProperty("layout").EnumerateArray())
                {
                    components.TryAdd(component.GetProperty("id").GetString() ?? "", component);
                }
            }

            _components = components;
        }

        return _components;
    }
}
