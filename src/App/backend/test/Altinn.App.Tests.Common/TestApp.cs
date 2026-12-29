using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Core.Internal.App;

namespace Altinn.App.Tests.Common;

/// <summary>
/// The files of an app in memory, for tests that need an <see cref="AppFiles"/> snapshot. Loaded by the same code
/// as an app folder on disk, so a test gets what the app would get from these files, including the errors.
/// Immutable: <see cref="With(string, string)"/> and <see cref="Without"/> return a new helper.
/// </summary>
/// <example>
/// <code>
/// var app = TestApp.Files(("ui/Task_1/Settings.json", """{ "pages": { "order": ["page"] } }"""));
/// AppFilesAccessor accessor = app.Accessor();
/// </code>
/// </example>
internal sealed class TestApp
{
    /// <summary>
    /// The application metadata a helper gets when it is not given one.
    /// </summary>
    public const string MinimalApplicationMetadata = """{ "id": "ttd/app", "org": "ttd" }""";

    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private readonly ImmutableSortedDictionary<string, ReadOnlyMemory<byte>> _files;

    private TestApp(ImmutableSortedDictionary<string, ReadOnlyMemory<byte>> files) => _files = files;

    /// <summary>
    /// An app with only <see cref="MinimalApplicationMetadata"/>.
    /// </summary>
    public static TestApp Files() => Files(Array.Empty<(string, byte[])>());

    /// <summary>
    /// An app with the given files, as UTF-8 text, and <see cref="MinimalApplicationMetadata"/> unless one of them
    /// is <c>config/applicationmetadata.json</c>.
    /// </summary>
    /// <param name="files">Paths relative to the app folder with '/' separators, and their contents</param>
    public static TestApp Files(params (string Path, string Contents)[] files) =>
        Files(files.Select(f => (f.Path, Encoding.UTF8.GetBytes(f.Contents))).ToArray());

    /// <summary>
    /// An app with the given files, and <see cref="MinimalApplicationMetadata"/> unless one of them is
    /// <c>config/applicationmetadata.json</c>.
    /// </summary>
    /// <param name="files">Paths relative to the app folder with '/' separators, and their contents</param>
    public static TestApp Files(params (string Path, byte[] Contents)[] files)
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        builder[AppFilesLoader.ApplicationMetadataPath] = Encoding.UTF8.GetBytes(MinimalApplicationMetadata);
        var given = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, contents) in files)
        {
            if (!given.Add(path))
            {
                throw new ArgumentException($"'{path}' is given more than once", nameof(files));
            }

            builder[path] = contents;
        }

        return new TestApp(builder.ToImmutable());
    }

    /// <summary>
    /// The files of an app folder on disk that the app reads, such as a test app in the repository, so a test can
    /// vary them with <see cref="With(string, string)"/> and <see cref="Without"/>.
    /// </summary>
    /// <param name="appDirectory">The app folder</param>
    public static TestApp FromDirectory(string appDirectory)
    {
        if (!Directory.Exists(appDirectory))
        {
            throw new DirectoryNotFoundException($"The app folder {appDirectory} does not exist");
        }

        var scan = AppFilesLoader.Scan(appDirectory);
        var builder = ImmutableSortedDictionary.CreateBuilder<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        foreach (var file in scan.Files)
        {
            builder[file.Stamp.RelativePath] = File.ReadAllBytes(Path.Join(scan.BasePath, file.Stamp.RelativePath));
        }

        return new TestApp(builder.ToImmutable());
    }

    /// <summary>
    /// The paths of the files, sorted ordinally.
    /// </summary>
    public IEnumerable<string> Paths => _files.Keys;

    /// <summary>
    /// The contents of a file, or null when the app has no such file.
    /// </summary>
    public ReadOnlyMemory<byte>? this[string path] => AppFiles.Find(_files, path);

    /// <summary>
    /// The app with a file added or replaced, as UTF-8 text.
    /// </summary>
    public TestApp With(string path, string contents) => With(path, Encoding.UTF8.GetBytes(contents));

    /// <summary>
    /// The app with a file added or replaced.
    /// </summary>
    public TestApp With(string path, byte[] contents) => new(_files.SetItem(path, contents));

    /// <summary>
    /// The app without a file, which may be <c>config/applicationmetadata.json</c>.
    /// </summary>
    public TestApp Without(string path) => new(_files.Remove(path));

    /// <summary>
    /// The app with <c>config/applicationmetadata.json</c> serialized from an object, such as an
    /// <c>ApplicationMetadata</c> or an anonymous object, with camelCase names and without null values, like the
    /// files Studio writes.
    /// </summary>
    public TestApp WithApplicationMetadata(object applicationMetadata) =>
        With(
            AppFilesLoader.ApplicationMetadataPath,
            JsonSerializer.SerializeToUtf8Bytes(applicationMetadata, _jsonSerializerOptions)
        );

    /// <summary>
    /// Loads the files as the app loads its folder.
    /// </summary>
    /// <exception cref="ApplicationConfigException">When the app would refuse the files.</exception>
    public AppFiles Load() => AppFilesLoader.Load(_files.Select(f => (f.Key, f.Value)));

    /// <summary>
    /// Loads and parses the files, as the app does before a snapshot becomes current.
    /// </summary>
    /// <param name="runtimeValues">What the application metadata gets from the app, or none</param>
    /// <exception cref="ApplicationConfigException">When the app would refuse the files.</exception>
    public ParsedAppFiles Parse(AppRuntimeValues? runtimeValues = null) => ParsedAppFiles.Parse(Load(), runtimeValues);

    /// <summary>
    /// An accessor with the loaded and parsed files as its current snapshot.
    /// </summary>
    /// <param name="runtimeValues">What the application metadata gets from the app, or none</param>
    /// <exception cref="ApplicationConfigException">When the app would refuse the files.</exception>
    public AppFilesAccessor Accessor(AppRuntimeValues? runtimeValues = null) => new(Load(), runtimeValues);
}
