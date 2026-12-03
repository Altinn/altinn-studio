using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.DataModeling.Generation;
using ProjectChecks = Altinn.Studio.Cli.Upgrade.v8Tov9.ProjectChecks.ProjectChecks;

namespace Altinn.Studio.StudioctlServer.Studioctl.DataModels;

/// <summary>
/// Generates the files of an app's data models from their JSON schemas, as Designer's "Generate models" does, and
/// adds or updates their data types in the application metadata.
/// </summary>
internal sealed class AppDataModelService : IDisposable
{
    internal const string ModelsFolder = "App/models";
    internal const string ApplicationMetadataFile = "App/config/applicationmetadata.json";
    internal const string SettingsFile = ".altinnstudio/settings.json";
    internal const string SchemaNotFoundCode = "SchemaNotFound";
    internal const string GenerationFailedCode = "GenerationFailed";

    private const string ProjectFile = "App/App.csproj";
    private const string SchemaSuffix = ".schema.json";
    private const string UseNullableReferenceTypesProperty = "useNullableReferenceTypes";
    private static readonly string[] _reservedNameSuffixes = [".json", ".xsd", ".cs"];
    private static readonly UTF8Encoding _utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim _generateLock = new(1, 1);
    private readonly AppDataModelGenerator _generator = new();

    public async Task<AppDataModelGenerateResult> GenerateAsync(
        AppDataModelGenerateRequest request,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(request.ProjectFolder))
            return AppDataModelGenerateResult.Invalid("projectFolder is required");

        var names = request.Models ?? [];
        if (request.All && names.Count > 0)
            return AppDataModelGenerateResult.Invalid("give data model names or all, not both");
        if (!request.All && names.Count == 0)
            return AppDataModelGenerateResult.Invalid("give data model names or all");
        if (names.FirstOrDefault(name => !IsValidName(name)) is { } invalidName)
            return AppDataModelGenerateResult.Invalid(
                $"invalid data model name '{invalidName}': give the schema file's name without {SchemaSuffix}"
            );

        var projectFolder = Path.GetFullPath(request.ProjectFolder);
        if (!Directory.Exists(projectFolder))
            return AppDataModelGenerateResult.Invalid($"projectFolder does not exist: {projectFolder}");
        if (!File.Exists(Path.Combine(projectFolder, ApplicationMetadataFile)))
            return AppDataModelGenerateResult.Invalid($"{ApplicationMetadataFile} does not exist in {projectFolder}");

        await _generateLock.WaitAsync(cancellationToken);
        try
        {
            // Each model is compiled with Roslyn, so the work gets a thread of its own instead of a pool thread.
            return await Task.Factory.StartNew(
                () =>
                    Generate(
                        projectFolder,
                        request.All ? null : names.Distinct(StringComparer.Ordinal).ToList(),
                        request.DryRun,
                        cancellationToken
                    ),
                cancellationToken,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            );
        }
        finally
        {
            _generateLock.Release();
        }
    }

    private AppDataModelGenerateResult Generate(
        string projectFolder,
        IReadOnlyList<string>? names,
        bool dryRun,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var metadata = ReadJsonObject(projectFolder, ApplicationMetadataFile);
            if (metadata is not { Json: { } metadataJson, Format: { } metadataFormat })
                return AppDataModelGenerateResult.Invalid(metadata.Problem);
            var settings = File.Exists(Path.Combine(projectFolder, SettingsFile))
                ? ReadJsonObject(projectFolder, SettingsFile)
                : null;
            if (settings is { Json: null })
                return AppDataModelGenerateResult.Invalid(settings.Problem);
            var app = new AppState(
                projectFolder,
                metadataJson,
                metadataFormat,
                ReadUseNullableReferenceTypes(settings?.Json),
                ReadIsV9OrNewer(projectFolder),
                dryRun
            );
            var schemaNames = SchemaNames(projectFolder);
            var results = new List<DataModelResult>();
            foreach (var name in names ?? schemaNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(
                    schemaNames.Contains(name, StringComparer.Ordinal)
                        ? GenerateModel(app, name)
                        : DataModelResult.Failed(
                            name,
                            new DataModelingError(
                                SchemaNotFoundCode,
                                $"{ModelsFolder}/{name}{SchemaSuffix} does not exist.",
                                null
                            )
                        )
                );
            }

            return AppDataModelGenerateResult.Completed(dryRun, results);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return AppDataModelGenerateResult.Failed(FileAccessDiagnostics.Describe(ex));
        }
    }

    private DataModelResult GenerateModel(AppState app, string name)
    {
        var schemaPath = Path.Combine(app.ProjectFolder, ModelsFolder, name + SchemaSuffix);
        AppDataModel dataModel;
        JsonObject metadata;
        AppDataTypeChange dataTypeChange;
        try
        {
            dataModel = _generator.Generate(
                new AppDataModelRequest(
                    name,
                    File.ReadAllText(schemaPath),
                    AppDataTypeJson.Read(app.Metadata),
                    app.UseNullableReferenceTypes
                )
                {
                    RefuseConflictsOfNewModel = true,
                }
            );
            metadata = (JsonObject)app.Metadata.DeepClone();
            dataTypeChange = AppDataTypeJson.Apply(metadata, name, dataModel.ClassRef, app.IsV9OrNewer);
        }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException or OperationCanceledException))
        {
            return DataModelResult.Failed(
                name,
                DataModelingError.From(ex) ?? new DataModelingError(GenerationFailedCode, ex.Message, null)
            );
        }

        var files = new List<DataModelFile>
        {
            WriteGenerated(app, $"{ModelsFolder}/{name}{SchemaSuffix}", dataModel.JsonSchema),
            WriteGenerated(app, $"{ModelsFolder}/{name}.cs", dataModel.CsharpClasses),
            WriteGenerated(app, $"{ModelsFolder}/{name}.xsd", dataModel.Xsd),
        };

        var modelMetadataPath = $"{ModelsFolder}/{name}.metadata.json";
        if (File.Exists(app.FullPath(modelMetadataPath)))
        {
            if (!app.DryRun)
                File.Delete(app.FullPath(modelMetadataPath));
            files.Add(new DataModelFile(modelMetadataPath, DataModelFileStatus.Deleted));
        }

        if (dataTypeChange == AppDataTypeChange.Unchanged)
        {
            files.Add(new DataModelFile(ApplicationMetadataFile, DataModelFileStatus.Unchanged));
        }
        else
        {
            if (!app.DryRun)
                File.WriteAllBytes(app.FullPath(ApplicationMetadataFile), app.MetadataFormat.Serialize(metadata));
            files.Add(new DataModelFile(ApplicationMetadataFile, DataModelFileStatus.Updated));
        }

        app.Metadata = metadata;
        return new DataModelResult(name, files, new DataModelDataType(name, dataModel.ClassRef, dataTypeChange), null);
    }

    /// <summary>
    /// Writes a generated file unless it already has the text. A file that differs only in its line endings or its
    /// byte order mark is left as it is, so that a checkout which converts line endings is not rewritten.
    /// </summary>
    private static DataModelFile WriteGenerated(AppState app, string relativePath, string text)
    {
        var path = app.FullPath(relativePath);
        DataModelFileStatus status;
        if (!File.Exists(path))
            status = DataModelFileStatus.Created;
        else if (HasText(File.ReadAllBytes(path), text))
            return new DataModelFile(relativePath, DataModelFileStatus.Unchanged);
        else
            status = DataModelFileStatus.Updated;

        if (!app.DryRun)
            File.WriteAllBytes(path, _utf8WithoutBom.GetBytes(text));
        return new DataModelFile(relativePath, status);
    }

    private static bool HasText(byte[] existing, string text)
    {
        try
        {
            var (existingText, _) = Utf8TextFile.Decode(existing);
            return string.Equals(
                NormalizeLineEndings(existingText),
                NormalizeLineEndings(text),
                StringComparison.Ordinal
            );
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>
    /// Reads the app's <c>useNullableReferenceTypes</c> setting. Designer treats a missing settings file or property
    /// as false. The file is only read: Designer creates and migrates it, studioctl does not.
    /// </summary>
    private static bool ReadUseNullableReferenceTypes(JsonObject? settings) =>
        settings is not null
        && settings
            .Where(property =>
                string.Equals(property.Key, UseNullableReferenceTypesProperty, StringComparison.OrdinalIgnoreCase)
            )
            .Any(property => property.Value?.GetValueKind() == JsonValueKind.True);

    private static JsonFile ReadJsonObject(string projectFolder, string relativePath)
    {
        string text;
        bool hasBom;
        try
        {
            (text, hasBom) = Utf8TextFile.Decode(File.ReadAllBytes(Path.Combine(projectFolder, relativePath)));
        }
        catch (DecoderFallbackException)
        {
            return JsonFile.Unreadable($"{relativePath} is not valid UTF-8");
        }

        try
        {
            return JsonNode.Parse(text) is JsonObject json
                ? new JsonFile(json, JsonFileFormat.Detect(text, hasBom), "")
                : JsonFile.Unreadable($"{relativePath} is not a JSON object");
        }
        catch (JsonException ex)
        {
            return JsonFile.Unreadable($"{relativePath} is not valid JSON: {ex.Message}");
        }
    }

    /// <summary>
    /// Whether the app uses the v9 app library or newer, as Designer decides it: by the version of the
    /// <c>Altinn.App.Api</c> package. An app that builds the library from source is taken to be on the newest one.
    /// </summary>
    private static bool ReadIsV9OrNewer(string projectFolder)
    {
        var projectFile = Path.Combine(projectFolder, ProjectFile);
        if (!File.Exists(projectFile))
            return false;

        try
        {
            var checks = new ProjectChecks(projectFile);
            return checks.HasAltinnProjectReferences() || checks.AppLibMajorVersion() >= 9;
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    private static List<string> SchemaNames(string projectFolder)
    {
        var modelsFolder = Path.Combine(projectFolder, ModelsFolder);
        if (!Directory.Exists(modelsFolder))
            return [];

        return Directory
            .EnumerateFiles(modelsFolder, "*" + SchemaSuffix)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(fileName => fileName.EndsWith(SchemaSuffix, StringComparison.Ordinal))
            .Select(fileName => fileName[..^SchemaSuffix.Length])
            .Where(name => name.Length > 0)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name)
        && name is not ("." or "..")
        && name.IndexOfAny(['/', '\\']) < 0
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !_reservedNameSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        _generateLock.Dispose();
    }

    private sealed record JsonFile(JsonObject? Json, JsonFileFormat? Format, string Problem)
    {
        public static JsonFile Unreadable(string problem) => new(null, null, problem);
    }

    private sealed class AppState(
        string projectFolder,
        JsonObject metadata,
        JsonFileFormat metadataFormat,
        bool useNullableReferenceTypes,
        bool isV9OrNewer,
        bool dryRun
    )
    {
        public string ProjectFolder { get; } = projectFolder;

        /// <summary>The application metadata with the data types of the models generated so far.</summary>
        public JsonObject Metadata { get; set; } = metadata;

        public JsonFileFormat MetadataFormat { get; } = metadataFormat;
        public bool UseNullableReferenceTypes { get; } = useNullableReferenceTypes;
        public bool IsV9OrNewer { get; } = isV9OrNewer;
        public bool DryRun { get; } = dryRun;

        public string FullPath(string relativePath) => Path.Combine(ProjectFolder, relativePath);
    }
}

internal sealed record AppDataModelGenerateRequest(
    string? ProjectFolder,
    IReadOnlyList<string>? Models,
    bool All,
    bool DryRun
);

internal enum AppDataModelGenerateResultKind
{
    Completed,
    Invalid,
    Failed,
}

internal sealed record AppDataModelGenerateResult(
    AppDataModelGenerateResultKind Kind,
    string Message,
    bool DryRun,
    IReadOnlyList<DataModelResult> Models
)
{
    public static AppDataModelGenerateResult Invalid(string message) =>
        new(AppDataModelGenerateResultKind.Invalid, message, false, []);

    /// <summary>A file could not be read or written. Models before it may have been written.</summary>
    public static AppDataModelGenerateResult Failed(string message) =>
        new(AppDataModelGenerateResultKind.Failed, message, false, []);

    public static AppDataModelGenerateResult Completed(bool dryRun, IReadOnlyList<DataModelResult> models) =>
        new(AppDataModelGenerateResultKind.Completed, "", dryRun, models);
}

internal enum DataModelFileStatus
{
    Created,
    Updated,
    Unchanged,
    Deleted,
}

/// <param name="Path">The path relative to the app's project folder, with <c>/</c>.</param>
internal sealed record DataModelFile(string Path, DataModelFileStatus Status);

internal sealed record DataModelDataType(string Id, string ClassRef, AppDataTypeChange Status);

/// <summary>The outcome for one model. A model with an error has no data type and no files, and nothing was written for it.</summary>
internal sealed record DataModelResult(
    string Name,
    IReadOnlyList<DataModelFile> Files,
    DataModelDataType? DataType,
    DataModelingError? Error
)
{
    public static DataModelResult Failed(string name, DataModelingError error) => new(name, [], null, error);
}
