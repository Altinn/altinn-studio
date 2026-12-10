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
    internal const string FileAccessFailedCode = "FileAccessFailed";

    private const string AppFolder = "App";
    private const string SchemaSuffix = ".schema.json";
    private const string UseNullableReferenceTypesProperty = "useNullableReferenceTypes";
    private static readonly string[] _reservedNameSuffixes = [".json", ".xsd", ".cs"];
    private static readonly UTF8Encoding _utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonDocumentOptions _strictJson = new() { AllowDuplicateProperties = false };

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
            string[] readFirst = [ApplicationMetadataFile, SettingsFile];
            if (readFirst.Select(path => LinkOnPath(projectFolder, path)).OfType<string>().FirstOrDefault() is { } link)
                return AppDataModelGenerateResult.Invalid(
                    $"{link} is a link, and studioctl does not read through links"
                );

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
                        ? GenerateModelOrFileError(app, name)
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

    private DataModelResult GenerateModelOrFileError(AppState app, string name)
    {
        try
        {
            return GenerateModel(app, name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DataModelResult.Failed(
                name,
                new DataModelingError(FileAccessFailedCode, FileAccessDiagnostics.Describe(ex), null)
            );
        }
    }

    private DataModelResult GenerateModel(AppState app, string name)
    {
        var schemaPath = $"{ModelsFolder}/{name}{SchemaSuffix}";
        var classPath = $"{ModelsFolder}/{name}.cs";
        var xsdPath = $"{ModelsFolder}/{name}.xsd";
        var modelMetadataPath = $"{ModelsFolder}/{name}.metadata.json";
        string[] paths = [schemaPath, classPath, xsdPath, modelMetadataPath, ApplicationMetadataFile];
        if (paths.Select(path => LinkOnPath(app.ProjectFolder, path)).OfType<string>().FirstOrDefault() is { } link)
            return DataModelResult.Failed(name, new DataModelingError(FileAccessFailedCode, LinkProblem(link), null));

        AppDataModel dataModel;
        JsonObject metadata;
        AppDataTypeChange dataTypeChange;
        List<DataModelDataType> otherDataTypes;
        try
        {
            string schema;
            try
            {
                (schema, _) = Utf8TextFile.Decode(File.ReadAllBytes(app.FullPath(schemaPath)));
            }
            catch (DecoderFallbackException)
            {
                return DataModelResult.Failed(
                    name,
                    new DataModelingError(GenerationFailedCode, $"{schemaPath} is not valid UTF-8", null)
                );
            }

            var dataTypes = AppDataTypeJson.Read(app.Metadata);
            dataModel = _generator.Generate(
                new AppDataModelRequest(name, schema, dataTypes, app.UseNullableReferenceTypes)
                {
                    RefuseConflictsOfNewModel = true,
                }
            );
            ThrowIfAnotherModelHasClass(app, name, dataTypes, dataModel.ClassRef);
            metadata = (JsonObject)app.Metadata.DeepClone();
            dataTypeChange = AppDataTypeJson.Apply(metadata, name, dataModel.ClassRef, app.IsV9OrNewer);
            otherDataTypes = ApplyToDataTypesSharingClass(app, metadata, name, dataTypes, dataModel.ClassRef);
        }
        catch (Exception ex) when (ex is not (IOException or UnauthorizedAccessException or OperationCanceledException))
        {
            return DataModelResult.Failed(
                name,
                DataModelingError.From(ex) ?? new DataModelingError(GenerationFailedCode, ex.Message, null)
            );
        }

        var changes = new List<FileChange>();
        var files = new List<DataModelFile>
        {
            PlanGenerated(app, schemaPath, dataModel.JsonSchema, changes),
            PlanGenerated(app, classPath, dataModel.CsharpClasses, changes),
            PlanGenerated(app, xsdPath, dataModel.Xsd, changes),
        };

        if (ReadIfExists(app.FullPath(modelMetadataPath)) is { } modelMetadata)
        {
            changes.Add(new FileChange(modelMetadataPath, modelMetadata, null));
            files.Add(new DataModelFile(modelMetadataPath, DataModelFileStatus.Deleted));
        }

        if (dataTypeChange == AppDataTypeChange.Unchanged)
        {
            files.Add(new DataModelFile(ApplicationMetadataFile, DataModelFileStatus.Unchanged));
        }
        else
        {
            changes.Add(
                new FileChange(
                    ApplicationMetadataFile,
                    ReadIfExists(app.FullPath(ApplicationMetadataFile)),
                    app.MetadataFormat.Serialize(metadata)
                )
            );
            files.Add(new DataModelFile(ApplicationMetadataFile, DataModelFileStatus.Updated));
        }

        if (!app.DryRun)
            Apply(app, changes);

        app.Metadata = metadata;
        app.ModelsWithClassFile.Add(name);
        return new DataModelResult(
            name,
            files,
            new DataModelDataType(name, dataModel.ClassRef, dataTypeChange),
            otherDataTypes,
            null
        );
    }

    /// <summary>
    /// Gives the new class reference of a model whose class was renamed to the other data types that had its old
    /// class reference, so that they do not name a class that no longer exists. A data type with a C# file of its
    /// own is left as it is, since that file can declare the class. A schema alone declares nothing.
    /// </summary>
    private static List<DataModelDataType> ApplyToDataTypesSharingClass(
        AppState app,
        JsonObject metadata,
        string name,
        IReadOnlyList<AppDataType> dataTypes,
        string classRef
    )
    {
        var oldClassRef = dataTypes.FirstOrDefault(dataType => dataType.Id == name)?.ClassRef;
        if (oldClassRef is null || oldClassRef == classRef)
            return [];

        var ids = dataTypes
            .Where(dataType =>
                dataType.Id != name
                && string.Equals(dataType.ClassRef, oldClassRef, StringComparison.Ordinal)
                && !HasClassFile(app, dataType.Id)
            )
            .Select(dataType => dataType.Id)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var updated = new List<DataModelDataType>();
        foreach (var id in ids)
            updated.Add(
                new DataModelDataType(id, classRef, AppDataTypeJson.Apply(metadata, id, classRef, app.IsV9OrNewer))
            );
        return updated;
    }

    /// <summary>
    /// Refuses a model whose class another data model of the app declares in its own files, as both C# files would
    /// declare the class and the app would not build. The generator refuses this only for a new model; this also
    /// catches an existing model whose schema got the root type of another. A data type that shares the class of a
    /// model without having model files of its own is fine.
    /// </summary>
    private static void ThrowIfAnotherModelHasClass(
        AppState app,
        string name,
        IEnumerable<AppDataType> dataTypes,
        string classRef
    )
    {
        var typeName = classRef[(classRef.LastIndexOf('.') + 1)..];
        string[] classRefs = [DataModelClassRef.Flat(typeName), DataModelClassRef.Separate(typeName)];
        if (
            dataTypes.Any(dataType =>
                dataType.Id != name
                && classRefs.Contains(dataType.ClassRef, StringComparer.Ordinal)
                && HasModelFile(app, dataType.Id)
            )
        )
            throw new ModelWithTheSameBaseTypeAlreadyExists();
    }

    private static bool HasClassFile(AppState app, string name) =>
        app.ModelsWithClassFile.Contains(name)
        || (IsValidName(name) && File.Exists(app.FullPath($"{ModelsFolder}/{name}.cs")));

    private static bool HasModelFile(AppState app, string name) =>
        IsValidName(name)
        && (
            File.Exists(app.FullPath($"{ModelsFolder}/{name}.cs"))
            || File.Exists(app.FullPath($"{ModelsFolder}/{name}{SchemaSuffix}"))
        );

    /// <summary>
    /// Plans the write of a generated file unless it already has the text. A file that differs only in its line
    /// endings or its byte order mark is left as it is, so that a checkout which converts line endings is not
    /// rewritten.
    /// </summary>
    private static DataModelFile PlanGenerated(AppState app, string relativePath, string text, List<FileChange> changes)
    {
        var original = ReadIfExists(app.FullPath(relativePath));
        if (original is not null && HasText(original, text))
            return new DataModelFile(relativePath, DataModelFileStatus.Unchanged);

        changes.Add(new FileChange(relativePath, original, _utf8WithoutBom.GetBytes(text)));
        return new DataModelFile(
            relativePath,
            original is null ? DataModelFileStatus.Created : DataModelFileStatus.Updated
        );
    }

    /// <summary>
    /// Returns the first part of the path, below the project folder, that is a symbolic link or another reparse
    /// point, or null if there is none. A write through a link could change a file outside the app, and a read
    /// through one could wait forever, so links are refused before a file is opened. The project folder itself and
    /// its parents may be links.
    /// </summary>
    private static string? LinkOnPath(string projectFolder, string relativePath)
    {
        var parts = relativePath.Split('/');
        for (var count = 1; count <= parts.Length; count++)
        {
            var partPath = string.Join('/', parts.Take(count));
            var info = new FileInfo(Path.Combine(projectFolder, partPath));
            if (
                info.LinkTarget is not null
                || (
                    (info.Exists || Directory.Exists(info.FullName))
                    && info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                )
            )
                return partPath;
        }

        return null;
    }

    private static string LinkProblem(string link) => $"{link} is a link, and studioctl does not write through links";

    /// <summary>
    /// Makes the changes of one model. If one fails, the files changed so far get their original bytes back, as far
    /// as the file system lets them, so that the model's files and its data type do not disagree.
    /// </summary>
    private static void Apply(AppState app, List<FileChange> changes)
    {
        var started = 0;
        try
        {
            foreach (var change in changes)
            {
                started++;
                Write(app.FullPath(change.RelativePath), change.Bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var change in changes.Take(started))
            {
                try
                {
                    Write(app.FullPath(change.RelativePath), change.Original);
                }
                catch (Exception restoreEx) when (restoreEx is IOException or UnauthorizedAccessException)
                {
                    // The error of the change itself is the one to report.
                }
            }

            throw;
        }
    }

    private static void Write(string path, byte[]? bytes)
    {
        if (bytes is null)
            File.Delete(path);
        else
            File.WriteAllBytes(path, bytes);
    }

    private static byte[]? ReadIfExists(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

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
            return JsonNode.Parse(text, documentOptions: _strictJson) is JsonObject json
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
    /// The project file may have any name, so every project file in <c>App</c> is looked at.
    /// </summary>
    private static bool ReadIsV9OrNewer(string projectFolder)
    {
        var appFolder = Path.Combine(projectFolder, AppFolder);
        return LinkOnPath(projectFolder, AppFolder) is null
            && Directory.Exists(appFolder)
            && Directory
                .EnumerateFiles(appFolder, "*.csproj")
                .Where(projectFile => new FileInfo(projectFile).LinkTarget is null)
                .Any(IsV9OrNewerProject);
    }

    private static bool IsV9OrNewerProject(string projectFile)
    {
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

    /// <param name="Original">The bytes the file had, or null if it did not exist.</param>
    /// <param name="Bytes">The bytes to write, or null to delete the file.</param>
    private sealed record FileChange(string RelativePath, byte[]? Original, byte[]? Bytes);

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

        /// <summary>
        /// The models generated so far. A dry run does not write their C# files, so the files on disk cannot tell
        /// that these models have one.
        /// </summary>
        public HashSet<string> ModelsWithClassFile { get; } = new(StringComparer.Ordinal);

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

    /// <summary>A file the run needs before any model is generated could not be read.</summary>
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
/// <param name="OtherDataTypes">The data types without a C# file of their own that had the model's old class
/// reference and got its new one.</param>
internal sealed record DataModelResult(
    string Name,
    IReadOnlyList<DataModelFile> Files,
    DataModelDataType? DataType,
    IReadOnlyList<DataModelDataType> OtherDataTypes,
    DataModelingError? Error
)
{
    public static DataModelResult Failed(string name, DataModelingError error) => new(name, [], null, [], error);
}
