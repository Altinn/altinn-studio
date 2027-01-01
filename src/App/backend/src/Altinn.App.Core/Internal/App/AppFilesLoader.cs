using System.Collections.Immutable;
using System.Text.Json;
using Altinn.App.Core.Models.Calculation;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// Builds an <see cref="AppFiles"/> snapshot from the app folder, whose layout is fixed: the folder and file names
/// below are the ones Studio creates, and <see cref="Classify"/> knows them. <see cref="Scan"/> only reads directory
/// metadata, so that <see cref="AppFilesHostedService"/> can cheaply tell whether a reload is needed;
/// <see cref="Load(AppFilesScan)"/> reads and validates the contents. Tests build a snapshot from files in memory with
/// <see cref="Load(IEnumerable{ValueTuple{string, ReadOnlyMemory{byte}}})"/>, which treats them the same way.
/// </summary>
internal static class AppFilesLoader
{
    // Paths relative to the app folder, with '/' separators
    internal const string ConfigFolder = "config";
    internal const string ApplicationMetadataPath = "config/applicationmetadata.json";
    internal const string XacmlPolicyPath = "config/authorization/policy.xml";
    internal const string ProcessDefinitionPath = "config/process/process.bpmn";
    internal const string FrontendAssetsPath = "config/assets.json";
    internal const string TextsFolder = "config/texts";
    internal const string ModelsFolder = "models";
    internal const string OptionsFolder = "options";
    internal const string UiFolder = "ui";
    internal const string UiSettingsFileName = "Settings.json";
    internal const string FooterFileName = "footer.json";
    internal const string LayoutsFolderName = "layouts";
    internal const string CustomCssFolder = "wwwroot/custom-css";
    internal const string CustomJsFolder = "wwwroot/custom-js";
    internal const string LegacyIndexPagePath = "views/Home/Index.cshtml";

    private const string JsonExtension = ".json";
    private const string TextResourcePrefix = "resource.";

    private static readonly byte[] _utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Reads and validates the app files.
    /// </summary>
    /// <param name="basePath">Absolute path of the app folder, normally the content root of the host</param>
    /// <exception cref="ApplicationConfigException">With every problem found, when the app files cannot be loaded.</exception>
    public static AppFiles Load(string basePath) => Load(Scan(basePath));

    /// <summary>
    /// Lists the app files with their size and modification time, without reading the contents. There is no
    /// asynchronous directory enumeration in .NET, so this is synchronous.
    /// </summary>
    /// <param name="basePath">Absolute path of the app folder, normally the content root of the host</param>
    public static AppFilesScan Scan(string basePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(basePath);
        var scanner = new Scanner(Path.GetFullPath(basePath));

        // The folders that can hold app files. Classify decides which of their files are app files.
        scanner.AddFiles(ConfigFolder);
        scanner.AddFiles(Parent(XacmlPolicyPath));
        scanner.AddFiles(Parent(ProcessDefinitionPath));
        scanner.AddFiles(TextsFolder);
        scanner.AddFiles(ModelsFolder);
        scanner.AddFiles(OptionsFolder);
        scanner.AddFiles(UiFolder);
        foreach (var folder in scanner.DirectoryNames(UiFolder))
        {
            scanner.AddFiles($"{UiFolder}/{folder}");
            scanner.AddFiles($"{UiFolder}/{folder}/{LayoutsFolderName}");
        }
        scanner.AddFiles(CustomCssFolder);
        scanner.AddFiles(CustomJsFolder);
        scanner.AddFiles(Parent(LegacyIndexPagePath));

        return scanner.Build();
    }

    /// <summary>
    /// What an app file is, from its path, or null when the app does not read the file. The one place that knows
    /// the folder and file names of the app files, used for files on disk and in memory alike.
    /// </summary>
    /// <param name="relativePath">Path relative to the app folder with '/' separators, matched ordinally</param>
    /// <returns>The kind, the key (language, data type id, option id, ui folder or custom file name, depending on
    /// the kind, otherwise empty) and the layout page (for <see cref="AppFileKind.Layout"/>, otherwise empty)</returns>
    internal static (AppFileKind Kind, string Key, string Page)? Classify(string relativePath)
    {
        switch (relativePath)
        {
            case ApplicationMetadataPath:
                return (AppFileKind.ApplicationMetadata, "", "");
            case XacmlPolicyPath:
                return (AppFileKind.XacmlPolicy, "", "");
            case ProcessDefinitionPath:
                return (AppFileKind.ProcessDefinition, "", "");
            case FrontendAssetsPath:
                return (AppFileKind.FrontendAssets, "", "");
            case LegacyIndexPagePath:
                return (AppFileKind.LegacyIndexPage, "", "");
        }

        var segments = relativePath.Split('/');
        if (segments.Any(s => s.Length == 0))
        {
            return null;
        }

        string name = segments[^1];
        string folder = string.Join('/', segments[..^1]);
        switch (segments.Length)
        {
            case 2 when folder == ModelsFolder:
                return ClassifyModelFile(name) is ({ } kind, { } dataTypeId) ? (kind, dataTypeId, "") : null;
            case 2 when folder == OptionsFolder:
                return JsonName(name) is { } optionId ? (AppFileKind.Options, optionId, "") : null;
            case 2 when folder == UiFolder && name == UiSettingsFileName:
                return (AppFileKind.UiSettings, "", "");
            case 2 when folder == UiFolder && name == FooterFileName:
                return (AppFileKind.Footer, "", "");
            case 3 when folder == TextsFolder:
                return
                    name.Length > TextResourcePrefix.Length + JsonExtension.Length
                    && name.StartsWith(TextResourcePrefix, StringComparison.Ordinal)
                    && name.EndsWith(JsonExtension, StringComparison.Ordinal)
                    ? (AppFileKind.TextResource, name[TextResourcePrefix.Length..^JsonExtension.Length], "")
                    : null;
            case 3 when folder == CustomCssFolder:
                return (AppFileKind.CustomCss, name, "");
            case 3 when folder == CustomJsFolder:
                return (AppFileKind.CustomJs, name, "");
            case 3 when segments[0] == UiFolder && name == UiSettingsFileName:
                return (AppFileKind.UiFolderSettings, segments[1], "");
            case 4 when segments[0] == UiFolder && segments[2] == LayoutsFolderName:
                return JsonName(name) is { } page ? (AppFileKind.Layout, segments[1], page) : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Reads the contents of the scanned files, validates that every json file parses, that every calculation file
    /// is a valid calculation configuration and that the application metadata file exists, and builds the snapshot. The files are read on the calling thread, as the host reads
    /// its configuration files: an app has at most a few hundred small files, read once at startup.
    /// </summary>
    /// <exception cref="ApplicationConfigException">With every problem found, when the app files cannot be loaded.</exception>
    public static AppFiles Load(AppFilesScan scan) =>
        Load(scan.Files, scan.Stamps, file => File.ReadAllBytes(Path.Join(scan.BasePath, file.Stamp.RelativePath)));

    /// <summary>
    /// Builds the snapshot from files in memory, such as in tests, the same way as from the app folder: each path is
    /// classified by <see cref="Classify"/>, files the app does not read are ignored, a UTF-8 byte order mark is
    /// removed and the same problems are reported. There is no modification time, so the stamps have the path, the
    /// size and zero ticks, and <see cref="AppFiles.IsLoadedFrom"/> does not match a scan of a folder.
    /// </summary>
    /// <param name="files">Paths relative to the app folder with '/' separators, and the contents of each file</param>
    /// <exception cref="ArgumentException">When a path starts with '/', has a '\' or an empty, '.' or '..'
    /// segment, or is given more than once.</exception>
    /// <exception cref="ApplicationConfigException">With every problem found, when the app files cannot be loaded.</exception>
    internal static AppFiles Load(IEnumerable<(string Path, ReadOnlyMemory<byte> Contents)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var scanned = new List<(ScannedFile File, ReadOnlyMemory<byte> Contents)>();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, contents) in files)
        {
            if (path.Length == 0 || path.Contains('\\') || path.Split('/').Any(s => s is "" or "." or ".."))
            {
                throw new ArgumentException($"'{path}' is not a relative path with '/' separators", nameof(files));
            }

            if (!paths.Add(path))
            {
                throw new ArgumentException($"'{path}' is given more than once", nameof(files));
            }

            if (Classify(path) is var (kind, key, page))
            {
                scanned.Add((new ScannedFile(new AppFileStamp(path, contents.Length, 0), kind, key, page), contents));
            }
        }

        scanned.Sort((a, b) => string.CompareOrdinal(a.File.Stamp.RelativePath, b.File.Stamp.RelativePath));
        var byPath = scanned.ToDictionary(f => f.File.Stamp.RelativePath, f => f.Contents, StringComparer.Ordinal);
        ImmutableArray<ScannedFile> scannedFiles = [.. scanned.Select(f => f.File)];
        return Load(scannedFiles, [.. scannedFiles.Select(f => f.Stamp)], file => byPath[file.Stamp.RelativePath]);
    }

    /// <param name="files">The app files, sorted by path</param>
    /// <param name="stamps">The stamps of <paramref name="files"/></param>
    /// <param name="read">Reads the contents of a file, with any byte order mark. May throw
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>, which are reported as problems.</param>
    private static AppFiles Load(
        ImmutableArray<ScannedFile> files,
        ImmutableArray<AppFileStamp> stamps,
        Func<ScannedFile, ReadOnlyMemory<byte>> read
    )
    {
        var contents = new ReadOnlyMemory<byte>[files.Length];
        var errors = new List<AppFileDiagnostic>();

        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            string path = file.Stamp.RelativePath;
            if (!HasContents(file.Kind))
            {
                continue;
            }

            ReadOnlyMemory<byte> bytes;
            try
            {
                bytes = WithoutBom(read(file));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                errors.Add(Error(path, e.Message));
                continue;
            }

            if (IsJson(file.Kind))
            {
                try
                {
                    using var _ = JsonDocument.Parse(bytes, AppFileJson.DocumentOptions);
                }
                catch (JsonException e)
                {
                    errors.Add(Error(path, e.Message));
                    continue;
                }
            }

            if (file.Kind == AppFileKind.ModelCalculation)
            {
                try
                {
                    CalculationConfig.Parse(bytes, path);
                }
                catch (JsonException e)
                {
                    // The parser starts its message with the path
                    string prefix = $"{path}: ";
                    errors.Add(
                        Error(
                            path,
                            e.Message.StartsWith(prefix, StringComparison.Ordinal)
                                ? e.Message[prefix.Length..]
                                : e.Message
                        )
                    );
                    continue;
                }
            }

            contents[i] = bytes;
        }

        if (!files.Any(f => f.Kind == AppFileKind.ApplicationMetadata))
        {
            errors.Add(Error(ApplicationMetadataPath, "the application metadata file is missing"));
        }

        if (errors.Count > 0)
        {
            throw CannotLoad(errors);
        }

        return Build(files, contents, stamps);
    }

    /// <summary>
    /// The exception for app files that cannot be loaded, listing every error sorted, one per line as
    /// <c>{path}: {message}</c>, and with the errors in <see cref="ApplicationConfigException.Problems"/>. Shared
    /// with <see cref="ParsedAppFiles.Parse"/>, so a broken app reports problems in one format wherever they are
    /// found.
    /// </summary>
    /// <param name="errors">The errors</param>
    internal static ApplicationConfigException CannotLoad(IEnumerable<AppFileDiagnostic> errors)
    {
        ImmutableArray<AppFileDiagnostic> sorted = [.. errors.OrderBy(Line, StringComparer.Ordinal)];
        return new ApplicationConfigException(
            "The app files cannot be loaded. Fix the following and restart the app:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, sorted.Select(e => $" - {Line(e)}"))
        )
        {
            Problems = sorted,
        };
    }

    private static string Line(AppFileDiagnostic error) => $"{error.Path}: {error.Message}";

    private static AppFileDiagnostic Error(string path, string message) => new(LogLevel.Error, path, message);

    private static string Parent(string relativePath) => relativePath[..relativePath.LastIndexOf('/')];

    private static AppFiles Build(
        ImmutableArray<ScannedFile> files,
        ReadOnlyMemory<byte>[] contents,
        ImmutableArray<AppFileStamp> stamps
    )
    {
        ReadOnlyMemory<byte>? applicationMetadata = null;
        ReadOnlyMemory<byte>? xacmlPolicy = null;
        ReadOnlyMemory<byte>? processDefinition = null;
        ReadOnlyMemory<byte>? frontendAssets = null;
        ReadOnlyMemory<byte>? uiSettings = null;
        ReadOnlyMemory<byte>? footer = null;
        bool hasLegacyIndexPage = false;
        var texts = ImmutableSortedDictionary.CreateBuilder<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var options = ImmutableSortedDictionary.CreateBuilder<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var models = new SortedDictionary<string, ModelBuilder>(StringComparer.Ordinal);
        var uiFolders = new SortedDictionary<string, UiFolderBuilder>(StringComparer.Ordinal);
        var customCss = ImmutableArray.CreateBuilder<string>();
        var customJs = ImmutableArray.CreateBuilder<string>();

        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            var content = contents[i];
            switch (file.Kind)
            {
                case AppFileKind.ApplicationMetadata:
                    applicationMetadata = content;
                    break;
                case AppFileKind.XacmlPolicy:
                    xacmlPolicy = content;
                    break;
                case AppFileKind.ProcessDefinition:
                    processDefinition = content;
                    break;
                case AppFileKind.FrontendAssets:
                    frontendAssets = content;
                    break;
                case AppFileKind.TextResource:
                    texts[file.Key] = content;
                    break;
                case AppFileKind.ModelJsonSchema:
                    Model(file.Key).JsonSchema = content;
                    break;
                case AppFileKind.ModelXsd:
                    Model(file.Key).XsdSchema = content;
                    break;
                case AppFileKind.ModelPrefill:
                    Model(file.Key).Prefill = content;
                    break;
                case AppFileKind.ModelValidation:
                    Model(file.Key).ValidationConfiguration = content;
                    break;
                case AppFileKind.ModelCalculation:
                    Model(file.Key).CalculationConfiguration = content;
                    break;
                case AppFileKind.Options:
                    options[file.Key] = content;
                    break;
                case AppFileKind.UiSettings:
                    uiSettings = content;
                    break;
                case AppFileKind.Footer:
                    footer = content;
                    break;
                case AppFileKind.UiFolderSettings:
                    UiFolder(file.Key).Settings = content;
                    break;
                case AppFileKind.Layout:
                    UiFolder(file.Key).Layouts[file.Page] = content;
                    break;
                case AppFileKind.CustomCss:
                    customCss.Add(file.Key);
                    break;
                case AppFileKind.CustomJs:
                    customJs.Add(file.Key);
                    break;
                case AppFileKind.LegacyIndexPage:
                    hasLegacyIndexPage = true;
                    break;
                default:
                    throw new InvalidOperationException($"Unknown app file kind {file.Kind}");
            }
        }

        // Files are sorted by path, so the css and js names are already in ordinal order
        return new AppFiles(
            applicationMetadata,
            xacmlPolicy,
            processDefinition,
            frontendAssets,
            texts.ToImmutable(),
            models.ToImmutableSortedDictionary(m => m.Key, m => m.Value.Build(), StringComparer.Ordinal),
            options.ToImmutable(),
            new UiFiles(
                uiSettings,
                footer,
                uiFolders.ToImmutableSortedDictionary(f => f.Key, f => f.Value.Build(), StringComparer.Ordinal)
            ),
            customCss.ToImmutable(),
            customJs.ToImmutable(),
            hasLegacyIndexPage,
            stamps
        );

        ModelBuilder Model(string dataTypeId)
        {
            if (!models.TryGetValue(dataTypeId, out var builder))
            {
                builder = new ModelBuilder();
                models[dataTypeId] = builder;
            }

            return builder;
        }

        UiFolderBuilder UiFolder(string folder)
        {
            if (!uiFolders.TryGetValue(folder, out var builder))
            {
                builder = new UiFolderBuilder();
                uiFolders[folder] = builder;
            }

            return builder;
        }
    }

    /// <summary>
    /// The kind of a file in the models folder and the data type id it belongs to, from its suffix.
    /// </summary>
    private static (AppFileKind? Kind, string? DataTypeId) ClassifyModelFile(string name)
    {
        ReadOnlySpan<(string Suffix, AppFileKind Kind)> suffixes =
        [
            (".schema.json", AppFileKind.ModelJsonSchema),
            (".prefill.json", AppFileKind.ModelPrefill),
            (".validation.json", AppFileKind.ModelValidation),
            (".calculation.json", AppFileKind.ModelCalculation),
            (".xsd", AppFileKind.ModelXsd),
        ];
        foreach (var (suffix, kind) in suffixes)
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
            {
                return (kind, name[..^suffix.Length]);
            }
        }

        return (null, null);
    }

    /// <summary>
    /// The name without the <c>.json</c> extension, or null for other files.
    /// </summary>
    private static string? JsonName(string fileName) =>
        fileName.Length > JsonExtension.Length && fileName.EndsWith(JsonExtension, StringComparison.Ordinal)
            ? fileName[..^JsonExtension.Length]
            : null;

    private static bool HasContents(AppFileKind kind) =>
        kind is not (AppFileKind.CustomCss or AppFileKind.CustomJs or AppFileKind.LegacyIndexPage);

    private static bool IsJson(AppFileKind kind) =>
        kind is not (AppFileKind.XacmlPolicy or AppFileKind.ProcessDefinition or AppFileKind.ModelXsd);

    /// <summary>
    /// Skips a leading UTF-8 byte order mark without copying.
    /// </summary>
    private static ReadOnlyMemory<byte> WithoutBom(ReadOnlyMemory<byte> bytes) =>
        bytes.Span.StartsWith(_utf8Bom) ? bytes[_utf8Bom.Length..] : bytes;

    /// <summary>
    /// Finds files by listing their folders and matching every path segment ordinally, instead of asking the file
    /// system for a path, so that a name that differs only in case is not found on Windows and macOS either. An app
    /// then behaves the same on a developer's machine as in the Linux container it is deployed to.
    /// </summary>
    private sealed class Scanner(string basePath)
    {
        private readonly List<ScannedFile> _files = [];
        private readonly Dictionary<string, Listing?> _listings = new(StringComparer.Ordinal);

        /// <summary>
        /// Adds the files in a folder that <see cref="Classify"/> recognizes.
        /// </summary>
        public void AddFiles(string relativeDirectory)
        {
            if (GetListing(relativeDirectory) is not { } listing)
            {
                return;
            }

            foreach (var (name, info) in listing.Files)
            {
                string relativePath = $"{relativeDirectory}/{name}";
                if (Classify(relativePath) is var (kind, key, page))
                {
                    _files.Add(
                        new ScannedFile(
                            new AppFileStamp(relativePath, info.Length, info.LastWriteTimeUtc.Ticks),
                            kind,
                            key,
                            page
                        )
                    );
                }
            }
        }

        public IEnumerable<string> DirectoryNames(string relativeDirectory) =>
            GetListing(relativeDirectory) is { } listing ? listing.Directories.Keys : [];

        public AppFilesScan Build()
        {
            _files.Sort((a, b) => string.CompareOrdinal(a.Stamp.RelativePath, b.Stamp.RelativePath));
            return new AppFilesScan(basePath, [.. _files]);
        }

        /// <summary>
        /// The entries of a folder below the app folder, or null when the folder does not exist with that exact name.
        /// </summary>
        private Listing? GetListing(string relativeDirectory)
        {
            if (_listings.TryGetValue(relativeDirectory, out var listing))
            {
                return listing;
            }

            DirectoryInfo? directory;
            if (relativeDirectory.Length == 0)
            {
                var root = new DirectoryInfo(basePath);
                directory = root.Exists ? root : null;
            }
            else
            {
                var (parent, name) = Split(relativeDirectory);
                directory = GetListing(parent)?.Directories.GetValueOrDefault(name);
            }

            listing = directory is null ? null : Listing.Of(directory);
            _listings[relativeDirectory] = listing;
            return listing;
        }

        private static (string Parent, string Name) Split(string relativePath)
        {
            int slash = relativePath.LastIndexOf('/');
            return slash < 0 ? ("", relativePath) : (relativePath[..slash], relativePath[(slash + 1)..]);
        }

        private sealed class Listing
        {
            public Dictionary<string, FileInfo> Files { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, DirectoryInfo> Directories { get; } = new(StringComparer.Ordinal);

            public static Listing Of(DirectoryInfo directory)
            {
                var listing = new Listing();
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    switch (entry)
                    {
                        case FileInfo file:
                            listing.Files[file.Name] = file;
                            break;
                        case DirectoryInfo subDirectory:
                            listing.Directories[subDirectory.Name] = subDirectory;
                            break;
                    }
                }

                return listing;
            }
        }
    }

    private sealed class ModelBuilder
    {
        public ReadOnlyMemory<byte>? JsonSchema { get; set; }
        public ReadOnlyMemory<byte>? XsdSchema { get; set; }
        public ReadOnlyMemory<byte>? Prefill { get; set; }
        public ReadOnlyMemory<byte>? ValidationConfiguration { get; set; }
        public ReadOnlyMemory<byte>? CalculationConfiguration { get; set; }

        public AppModelFiles Build() =>
            new(JsonSchema, XsdSchema, Prefill, ValidationConfiguration, CalculationConfiguration);
    }

    private sealed class UiFolderBuilder
    {
        public ReadOnlyMemory<byte>? Settings { get; set; }
        public ImmutableSortedDictionary<string, ReadOnlyMemory<byte>>.Builder Layouts { get; } =
            ImmutableSortedDictionary.CreateBuilder<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);

        public UiFolderFiles Build() => new(Settings, Layouts.ToImmutable());
    }
}

/// <summary>
/// The result of <see cref="AppFilesLoader.Scan"/>: which app files exist on disk, without their contents.
/// </summary>
internal sealed class AppFilesScan
{
    internal AppFilesScan(string basePath, ImmutableArray<ScannedFile> files)
    {
        BasePath = basePath;
        Files = files;
        Stamps = [.. files.Select(f => f.Stamp)];
    }

    /// <summary>
    /// Absolute path of the app folder the relative paths are resolved against.
    /// </summary>
    internal string BasePath { get; }

    internal ImmutableArray<ScannedFile> Files { get; }

    /// <summary>
    /// Path, size and modification time of every scanned file, sorted by path.
    /// </summary>
    public ImmutableArray<AppFileStamp> Stamps { get; }
}

internal enum AppFileKind
{
    ApplicationMetadata,
    XacmlPolicy,
    ProcessDefinition,
    FrontendAssets,
    TextResource,
    ModelJsonSchema,
    ModelXsd,
    ModelPrefill,
    ModelValidation,
    ModelCalculation,
    Options,
    UiSettings,
    Footer,
    UiFolderSettings,
    Layout,
    CustomCss,
    CustomJs,
    LegacyIndexPage,
}

/// <param name="Stamp">Path, size and modification time</param>
/// <param name="Kind">What the file is</param>
/// <param name="Key">Language, data type id, option id, ui folder or custom file name, depending on the kind</param>
/// <param name="Page">The layout page, for <see cref="AppFileKind.Layout"/></param>
internal readonly record struct ScannedFile(AppFileStamp Stamp, AppFileKind Kind, string Key, string Page);
