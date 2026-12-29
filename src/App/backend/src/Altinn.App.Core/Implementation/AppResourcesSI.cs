using System.Text;
using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Calculation;
using Altinn.App.Core.Models.Layout;
using Altinn.Platform.Storage.Interface.Models;
using Newtonsoft.Json;
using static System.Text.Json.JsonSerializer;

namespace Altinn.App.Core.Implementation;

/// <summary>
/// App implementation of the execution service needed for executing an Altinn Core Application (Functional term).
/// </summary>
/// <remarks>
/// Every method reads the current <see cref="AppFiles"/> snapshot, which is loaded into memory before the app starts
/// and replaced when the files change on disk in Development.
/// </remarks>
internal sealed class AppResourcesSI : IAppResources
{
    private static readonly JsonSerializerOptions _jsonSerializerOptions = AppFileJson.CreateSerializerOptions(
        new() { PropertyNameCaseInsensitive = true }
    );

    private const string TextResourcePrefix = "resource.";
    private const string JsonExtension = ".json";

    private readonly AppFilesAccessor _appFiles;
    private readonly IAppMetadata _appMetadata;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppResourcesSI"/> class.
    /// </summary>
    /// <param name="appFiles">The app resource files.</param>
    /// <param name="appMetadata">The application metadata.</param>
    public AppResourcesSI(AppFilesAccessor appFiles, IAppMetadata appMetadata)
    {
        _appFiles = appFiles;
        _appMetadata = appMetadata;
    }

    /// <inheritdoc />
    /// <remarks>
    /// The texts folder only ever holds <c>resource.{language}.json</c> files, so any other name yields null.
    /// </remarks>
    public byte[] GetText(string org, string app, string textResource)
    {
        if (
            textResource.Length > TextResourcePrefix.Length + JsonExtension.Length
            && textResource.StartsWith(TextResourcePrefix, StringComparison.Ordinal)
            && textResource.EndsWith(JsonExtension, StringComparison.Ordinal)
        )
        {
            string language = textResource[TextResourcePrefix.Length..^JsonExtension.Length];
            if (_appFiles.Current.GetTextResource(language) is { } bytes)
            {
                // Copied, as the caller owns the returned array and the snapshot must not change
                return bytes.ToArray();
            }
        }

#nullable disable
        return null;
#nullable restore
    }

    /// <inheritdoc />
    public Task<TextResource?> GetTexts(string org, string app, string language)
    {
        if (_appFiles.Current.GetTextResource(language) is not { } bytes)
        {
            return Task.FromResult<TextResource?>(null);
        }

        TextResource textResource =
            Deserialize<TextResource>(bytes.Span, _jsonSerializerOptions)
            ?? throw new System.Text.Json.JsonException("Failed to deserialize text resource");
        textResource.Id = $"{org}-{app}-{language}";
        textResource.Org = org;
        textResource.Language = language;

        return Task.FromResult<TextResource?>(textResource);
    }

    /// <inheritdoc/>
    public string GetModelJsonSchema(string dataTypeId)
    {
        return ToStringOrNull(_appFiles.Current.GetModelFiles(dataTypeId)?.JsonSchema)
            ?? throw new FileNotFoundException($"Could not find the json schema for data type '{dataTypeId}'");
    }

    /// <inheritdoc />
    public string? GetPrefillJson(string dataTypeId = "ServiceModel")
    {
        return ToStringOrNull(_appFiles.Current.GetModelFiles(dataTypeId)?.Prefill);
    }

    /// <inheritdoc />
    public string GetClassRefForLogicDataType(string dataType)
    {
        ApplicationMetadata applicationMetadata = _appMetadata.ApplicationMetadata;
        string classRef = string.Empty;

        DataType? element = applicationMetadata.DataTypes.SingleOrDefault(d =>
            d.Id.Equals(dataType, StringComparison.Ordinal)
        );

        if (element != null)
        {
            classRef = element.AppLogic.ClassRef;
        }

        return classRef;
    }

    /// <inheritdoc />
    public string GetLayoutsInFolder(string folderId)
    {
        Dictionary<string, object> layouts = new Dictionary<string, object>();

        if (_appFiles.Current.Ui.GetFolder(folderId) is { } folder)
        {
            foreach (var page in folder.GetLayoutPages())
            {
                if (folder.GetLayout(page) is { } bytes)
                {
                    string data = Encoding.UTF8.GetString(bytes.Span);
                    // ! TODO: this null-forgiving operator should be fixed/removed for the next major release
                    layouts.Add(page, JsonConvert.DeserializeObject<object>(data)!);
                }
            }
        }

        return JsonConvert.SerializeObject(layouts);
    }

    /// <inheritdoc />
    public LayoutModel? GetLayoutModelForFolder(string folder)
    {
        // Parsed once per snapshot, and shared by every request
        var folders = _appFiles.Parsed.UiFolders;
        if (!folders.Any(f => f.Name == folder))
        {
            return null;
        }

        return new LayoutModel(folders, folder);
    }

    /// <inheritdoc />
    public UiConfiguration? GetUiConfiguration() => GetUiConfiguration(_appFiles.Current);

    private static UiConfiguration? GetUiConfiguration(AppFiles files)
    {
        var folders = new Dictionary<string, LayoutSettings>(StringComparer.Ordinal);

        foreach (var folderId in files.Ui.GetFolderIds())
        {
            if (DeserializeOrNull<LayoutSettings>(files.Ui.GetFolder(folderId)?.Settings) is { } settings)
            {
                folders[folderId] = settings;
            }
        }

        if (folders.Count == 0)
        {
            return null;
        }

        var globalSettings = GetGlobalUiSettings(files);
        return new UiConfiguration { Folders = folders, Settings = globalSettings };
    }

    /// <inheritdoc />
    public string? GetLayoutSettingsStringForFolder(string folder)
    {
        return ToStringOrNull(GetSettingsBytes(folder));
    }

    /// <inheritdoc />
    public LayoutSettings? GetLayoutSettingsForFolder(string? folder)
    {
        return DeserializeOrNull<LayoutSettings>(GetSettingsBytes(folder));
    }

    /// <inheritdoc />
    public GlobalPageSettings? GetGlobalUiSettings() => GetGlobalUiSettings(_appFiles.Current);

    private static GlobalPageSettings? GetGlobalUiSettings(AppFiles files)
    {
        string? settingsString = ToStringOrNull(files.Ui.Settings);
        if (string.IsNullOrWhiteSpace(settingsString))
        {
            return null;
        }

        return Deserialize<GlobalPageSettings>(settingsString, _jsonSerializerOptions);
    }

    /// <inheritdoc />
    public Task<string?> GetFooter()
    {
        return Task.FromResult(ToStringOrNull(_appFiles.Current.Ui.Footer));
    }

    /// <inheritdoc />
    public string? GetValidationConfiguration(string dataTypeId)
    {
        return ToStringOrNull(_appFiles.Current.GetModelFiles(dataTypeId)?.ValidationConfiguration);
    }

    /// <inheritdoc />
    public string? GetXsdSchema(string dataTypeId)
    {
        return ToStringOrNull(_appFiles.Current.GetModelFiles(dataTypeId)?.XsdSchema);
    }

    /// <inheritdoc />
    public CalculationConfig? GetCalculationConfig(string dataTypeId)
    {
        if (_appFiles.Current.GetModelFiles(dataTypeId)?.CalculationConfiguration is not { } bytes)
        {
            return null;
        }

        return CalculationConfig.Parse(bytes, $"models/{dataTypeId}.calculation.json");
    }

    /// <summary>
    /// The layout settings for a folder, or the global ui settings when no folder is given.
    /// </summary>
    private ReadOnlyMemory<byte>? GetSettingsBytes(string? folder)
    {
        var ui = _appFiles.Current.Ui;
        if (string.IsNullOrEmpty(folder))
        {
            return ui.Settings;
        }

        return ui.GetFolder(folder)?.Settings;
    }

    private static T? DeserializeOrNull<T>(ReadOnlyMemory<byte>? bytes) =>
        bytes is { } value ? Deserialize<T>(value.Span, _jsonSerializerOptions) : default;

    private static string? ToStringOrNull(ReadOnlyMemory<byte>? bytes) =>
        bytes is { } value ? Encoding.UTF8.GetString(value.Span) : null;
}
