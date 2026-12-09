using System.Text.Json.Nodes;
using Altinn.Studio.DataModeling.Generation;
using Altinn.Studio.StudioctlServer.Studioctl.DataModels;

namespace Studioctl.Tests.DataModels;

public sealed class AppDataModelServiceTests : IDisposable
{
    private const string MetadataPath = "App/config/applicationmetadata.json";

    private readonly DataModelApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Generate_NewModel_CreatesTheFilesAndAddsTheDataType()
    {
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        var result = await _app.Generate("model");

        var model = Assert.Single(Completed(result).Models);
        Assert.Null(model.Error);
        Assert.Equal(
            [
                new DataModelFile("App/models/model.schema.json", DataModelFileStatus.Updated),
                new DataModelFile("App/models/model.cs", DataModelFileStatus.Created),
                new DataModelFile("App/models/model.xsd", DataModelFileStatus.Created),
                new DataModelFile(MetadataPath, DataModelFileStatus.Updated),
            ],
            model.Files
        );
        Assert.Equal(
            new DataModelDataType("model", "Altinn.App.Models.model.model", AppDataTypeChange.Added),
            model.DataType
        );
        Assert.Contains(
            "namespace Altinn.App.Models.model",
            _app.ReadText("App/models/model.cs"),
            StringComparison.Ordinal
        );
        Assert.Contains("name=\"name\"", _app.ReadText("App/models/model.xsd"), StringComparison.Ordinal);
        var dataType = DataType(_app.Metadata(), "model");
        Assert.Equal("Altinn.App.Models.model.model", (string?)dataType["appLogic"]?["classRef"]);
        Assert.Equal(true, (bool?)dataType["appLogic"]?["autoCreate"]);
        Assert.Equal("application/xml", (string?)dataType["allowedContentTypes"]?[0]);
        Assert.Equal(1, (int?)dataType["maxCount"]);
        Assert.Equal(1, (int?)dataType["minCount"]);
    }

    [Fact]
    public async Task Generate_SecondRun_ReportsEverythingUnchangedAndWritesNothing()
    {
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        Completed(await _app.Generate("model"));
        _app.BackdateFiles();
        var before = _app.Snapshot();

        var result = await _app.Generate("model");

        var model = Assert.Single(Completed(result).Models);
        Assert.All(model.Files, file => Assert.Equal(DataModelFileStatus.Unchanged, file.Status));
        Assert.Equal(4, model.Files.Count);
        Assert.Equal(AppDataTypeChange.Unchanged, model.DataType?.Status);
        AssertUnchanged(before, _app.Snapshot());
    }

    [Fact]
    public async Task DryRun_ReportsWhatARunWouldDoAndWritesNothing()
    {
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        _app.WriteText("App/models/model.metadata.json", "{}");
        _app.BackdateFiles();
        var before = _app.Snapshot();

        var dryRun = Completed(await _app.DryRun("model"));

        AssertUnchanged(before, _app.Snapshot());
        Assert.True(dryRun.DryRun);
        var run = Completed(await _app.Generate("model"));
        Assert.False(run.DryRun);
        Assert.Equal(run.Models.Select(Describe), dryRun.Models.Select(Describe));
        Assert.Contains(
            new DataModelFile("App/models/model.metadata.json", DataModelFileStatus.Deleted),
            dryRun.Models[0].Files
        );
    }

    [Fact]
    public async Task Generate_ExistingFilesWithCrlfAndBom_AreUnchangedAndKeepTheirBytes()
    {
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        Completed(await _app.Generate("model"));
        foreach (var file in new[] { "App/models/model.schema.json", "App/models/model.cs", "App/models/model.xsd" })
        {
            var crlf = _app.ReadText(file).Replace("\n", "\r\n", StringComparison.Ordinal);
            _app.WriteBytes(file, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(crlf)]);
        }
        _app.BackdateFiles();
        var before = _app.Snapshot();

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.All(model.Files, file => Assert.Equal(DataModelFileStatus.Unchanged, file.Status));
        AssertUnchanged(before, _app.Snapshot());
    }

    [Fact]
    public async Task Generate_ChangedSchema_UpdatesTheFilesWithLfAndNoBom()
    {
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        Completed(await _app.Generate("model"));
        _app.WriteBytes("App/models/model.cs", [0xEF, 0xBB, 0xBF, .. "stale\r\n"u8.ToArray()]);
        _app.WriteSchema(
            "model",
            DataModelApp.Schema("model", "name", "address").Replace("\n", "\r\n", StringComparison.Ordinal)
        );

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal(
            [
                DataModelFileStatus.Updated,
                DataModelFileStatus.Updated,
                DataModelFileStatus.Updated,
                DataModelFileStatus.Unchanged,
            ],
            model.Files.Select(file => file.Status)
        );
        foreach (var file in new[] { "App/models/model.schema.json", "App/models/model.cs", "App/models/model.xsd" })
        {
            var bytes = _app.ReadBytes(file);
            Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..], file);
            Assert.DoesNotContain((byte)'\r', bytes);
            Assert.Contains("address", _app.ReadText(file), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Generate_StaleModelMetadata_IsDeleted()
    {
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        _app.WriteText("App/models/model.metadata.json", "{}");

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Contains(new DataModelFile("App/models/model.metadata.json", DataModelFileStatus.Deleted), model.Files);
        Assert.False(_app.Exists("App/models/model.metadata.json"));
    }

    [Fact]
    public async Task Generate_InvalidSchema_FailsWithoutWriting()
    {
        _app.WriteSchema(
            "model",
            """
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "type": "object",
              "properties": { "root": { "$ref": "#/$defs/root" } },
              "$defs": { "root": { "properties": { "combination": { "anyOf": [] } } } }
            }
            """
        );
        _app.WriteText("App/models/model.metadata.json", "{}");
        _app.BackdateFiles();
        var before = _app.Snapshot();

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal("DM_06", model.Error?.Code);
        Assert.Empty(model.Files);
        Assert.Null(model.DataType);
        AssertUnchanged(before, _app.Snapshot());
    }

    [Fact]
    public async Task Generate_SchemaThatIsNotUtf8_FailsWithoutWriting()
    {
        var schema = System.Text.Encoding.Latin1.GetBytes(
            DataModelApp
                .Schema("model", "name")
                .Replace(
                    "\"type\": \"object\"",
                    "\"title\": \"Søknad\", \"type\": \"object\"",
                    StringComparison.Ordinal
                )
        );
        _app.WriteBytes("App/models/model.schema.json", schema);
        _app.BackdateFiles();
        var before = _app.Snapshot();

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal(AppDataModelService.GenerationFailedCode, model.Error?.Code);
        Assert.Equal("App/models/model.schema.json is not valid UTF-8", model.Error?.Message);
        Assert.Empty(model.Files);
        Assert.Equal(schema, _app.ReadBytes("App/models/model.schema.json"));
        AssertUnchanged(before, _app.Snapshot());
    }

    [Fact]
    public async Task Generate_FailedWrite_RestoresTheFilesOfTheModel()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Requires Unix file permissions.");
            return;
        }
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        Completed(await _app.Generate("model"));
        _app.WriteSchema("model", DataModelApp.Schema("renamed", "name", "address"));
        string[] modelFiles = ["App/models/model.schema.json", "App/models/model.cs", "App/models/model.xsd"];
        var before = modelFiles.ToDictionary(file => file, _app.ReadBytes, StringComparer.Ordinal);
        var metadataPath = _app.FullPath(MetadataPath);
        var mode = File.GetUnixFileMode(metadataPath);
        try
        {
            File.SetUnixFileMode(metadataPath, UnixFileMode.UserRead);
            Assert.SkipWhen(CanWrite(metadataPath), "File permissions are not enforced for this process.");

            var model = Assert.Single(Completed(await _app.Generate("model")).Models);

            Assert.Equal(AppDataModelService.FileAccessFailedCode, model.Error?.Code);
            Assert.Empty(model.Files);
            Assert.All(modelFiles, file => Assert.Equal(before[file], _app.ReadBytes(file)));
        }
        finally
        {
            File.SetUnixFileMode(metadataPath, mode);
        }
    }

    [Fact]
    public async Task Generate_FailedWriteOfOneModel_DoesNotStopTheOthers()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Requires Unix file permissions.");
            return;
        }
        _app.WriteSchema("b", DataModelApp.Schema("bee", "name"));
        Completed(await _app.Generate("b"));
        _app.WriteSchema("b", DataModelApp.Schema("renamed", "name", "address"));
        _app.WriteSchema("a", DataModelApp.Schema("ay", "name"));
        _app.WriteSchema("c", DataModelApp.Schema("cee", "name"));
        string[] bFiles = ["App/models/b.schema.json", "App/models/b.cs", "App/models/b.xsd"];
        var before = bFiles.ToDictionary(file => file, _app.ReadBytes, StringComparer.Ordinal);
        var classRefBefore = (string?)DataType(_app.Metadata(), "b")["appLogic"]?["classRef"];
        var classPath = _app.FullPath("App/models/b.cs");
        var mode = File.GetUnixFileMode(classPath);
        try
        {
            File.SetUnixFileMode(classPath, UnixFileMode.UserRead);
            Assert.SkipWhen(CanWrite(classPath), "File permissions are not enforced for this process.");

            var result = Completed(await _app.Generate("a", "b", "c"));

            Assert.Equal(["a", "b", "c"], result.Models.Select(model => model.Name));
            Assert.Null(result.Models[0].Error);
            Assert.Equal(AppDataTypeChange.Added, result.Models[0].DataType?.Status);
            Assert.Equal(AppDataModelService.FileAccessFailedCode, result.Models[1].Error?.Code);
            Assert.Contains("App/models/b.cs", result.Models[1].Error?.Message, StringComparison.Ordinal);
            Assert.Null(result.Models[2].Error);
            Assert.All(bFiles, file => Assert.Equal(before[file], _app.ReadBytes(file)));
            Assert.True(_app.Exists("App/models/a.cs"));
            Assert.True(_app.Exists("App/models/c.cs"));
            Assert.Equal(classRefBefore, (string?)DataType(_app.Metadata(), "b")["appLogic"]?["classRef"]);
            Assert.Equal(
                ["ref-data-as-pdf", "b", "a", "c"],
                DataTypes(_app.Metadata()).Select(dataType => (string?)dataType["id"])
            );
        }
        finally
        {
            File.SetUnixFileMode(classPath, mode);
        }
    }

    [Fact]
    public async Task Generate_ClassFileThatIsALink_IsRefused()
    {
        using var outside = new DataModelApp(appLibVersion: null);
        outside.WriteText("target.cs", "outside");
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        if (
            !TryCreateLink(() =>
                File.CreateSymbolicLink(_app.FullPath("App/models/model.cs"), outside.FullPath("target.cs"))
            )
        )
            return;
        var metadataBefore = _app.ReadBytes(MetadataPath);

        var dryRun = Assert.Single(Completed(await _app.DryRun("model")).Models);
        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal(model.Error?.Message, dryRun.Error?.Message);
        Assert.Equal(AppDataModelService.FileAccessFailedCode, model.Error?.Code);
        Assert.Equal("App/models/model.cs is a link, and studioctl does not write through links", model.Error?.Message);
        Assert.Equal("outside", outside.ReadText("target.cs"));
        Assert.False(_app.Exists("App/models/model.xsd"));
        Assert.Equal(metadataBefore, _app.ReadBytes(MetadataPath));
    }

    [Fact]
    public async Task Generate_SchemaThatIsALink_IsRefusedWithoutReadingIt()
    {
        using var outside = new DataModelApp(appLibVersion: null);
        outside.WriteText("target.schema.json", "not a schema");
        Directory.CreateDirectory(_app.FullPath("App/models"));
        if (
            !TryCreateLink(() =>
                File.CreateSymbolicLink(
                    _app.FullPath("App/models/model.schema.json"),
                    outside.FullPath("target.schema.json")
                )
            )
        )
            return;

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal(AppDataModelService.FileAccessFailedCode, model.Error?.Code);
        Assert.Equal(
            "App/models/model.schema.json is a link, and studioctl does not write through links",
            model.Error?.Message
        );
        Assert.Equal("not a schema", outside.ReadText("target.schema.json"));
        Assert.False(_app.Exists("App/models/model.cs"));
    }

    [Theory]
    [InlineData(AppDataModelService.ApplicationMetadataFile)]
    [InlineData(AppDataModelService.SettingsFile)]
    public async Task Run_FileReadFirstThatIsALink_IsRefused(string file)
    {
        using var outside = new DataModelApp(appLibVersion: null);
        outside.WriteText("target.json", "{}");
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        if (File.Exists(_app.FullPath(file)))
            File.Delete(_app.FullPath(file));
        if (Path.GetDirectoryName(_app.FullPath(file)) is { } folder)
            Directory.CreateDirectory(folder);
        if (!TryCreateLink(() => File.CreateSymbolicLink(_app.FullPath(file), outside.FullPath("target.json"))))
            return;

        var result = await _app.Generate("model");

        Assert.Equal(AppDataModelGenerateResultKind.Invalid, result.Kind);
        Assert.Equal($"{file} is a link, and studioctl does not read through links", result.Message);
        Assert.False(_app.Exists("App/models/model.cs"));
    }

    [Fact]
    public async Task Generate_ModelsFolderThatIsALink_IsRefused()
    {
        using var outside = new DataModelApp(appLibVersion: null);
        outside.WriteSchema("model", DataModelApp.Schema("model", "name"));
        var schemaBefore = outside.ReadBytes("App/models/model.schema.json");
        if (
            !TryCreateLink(() =>
                Directory.CreateSymbolicLink(_app.FullPath("App/models"), outside.FullPath("App/models"))
            )
        )
            return;
        var metadataBefore = _app.ReadBytes(MetadataPath);

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal(AppDataModelService.FileAccessFailedCode, model.Error?.Code);
        Assert.Equal("App/models is a link, and studioctl does not write through links", model.Error?.Message);
        Assert.Equal(
            ["model.schema.json"],
            Directory.EnumerateFileSystemEntries(outside.FullPath("App/models")).Select(Path.GetFileName)
        );
        Assert.Equal(schemaBefore, outside.ReadBytes("App/models/model.schema.json"));
        Assert.Equal(metadataBefore, _app.ReadBytes(MetadataPath));
    }

    [Fact]
    public async Task Generate_MissingSchema_ReportsSchemaNotFound()
    {
        var model = Assert.Single(Completed(await _app.Generate("missing")).Models);

        Assert.Equal(AppDataModelService.SchemaNotFoundCode, model.Error?.Code);
        Assert.Equal("App/models/missing.schema.json does not exist.", model.Error?.Message);
        Assert.Empty(model.Files);
    }

    [Fact]
    public async Task Generate_SchemaNameInAnotherCase_ReportsSchemaNotFound()
    {
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        var model = Assert.Single(Completed(await _app.Generate("Model")).Models);

        Assert.Equal(AppDataModelService.SchemaNotFoundCode, model.Error?.Code);
    }

    [Fact]
    public async Task Generate_NameOfAnotherDataType_IsRefused()
    {
        _app.WriteSchema("ref-data-as-pdf", DataModelApp.Schema("pdf", "name"));
        var before = _app.Metadata();

        var model = Assert.Single(Completed(await _app.Generate("ref-data-as-pdf")).Models);

        Assert.Equal(DataModelingErrorCodes.DataTypeWithTheSameNameExists, model.Error?.Code);
        Assert.Equal(before, _app.Metadata());
        Assert.False(_app.Exists("App/models/ref-data-as-pdf.cs"));
    }

    [Fact]
    public async Task Generate_ClassOfAnotherDataType_IsRefused()
    {
        _app.WriteMetadata(
            """
            {
              "dataTypes": [
                {
                  "id": "other",
                  "appLogic": {
                    "classRef": "Altinn.App.Models.shared.shared"
                  }
                }
              ]
            }

            """
        );
        _app.WriteSchema("model", DataModelApp.Schema("shared", "name"));
        var before = _app.Metadata();

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal(DataModelingErrorCodes.ModelWithTheSameTypeNameExists, model.Error?.Code);
        Assert.Equal(before, _app.Metadata());
        Assert.False(_app.Exists("App/models/model.cs"));
    }

    [Fact]
    public async Task Generate_SecondModelWithTheClassOfTheFirst_IsRefused()
    {
        _app.WriteSchema("first", DataModelApp.Schema("shared", "name"));
        _app.WriteSchema("second", DataModelApp.Schema("shared", "name"));

        var result = Completed(await _app.Generate("first", "second"));

        Assert.Null(result.Models[0].Error);
        Assert.Equal(DataModelingErrorCodes.ModelWithTheSameTypeNameExists, result.Models[1].Error?.Code);
        Assert.False(_app.Exists("App/models/second.cs"));
        Assert.Null(TryDataType(_app.Metadata(), "second"));
    }

    [Fact]
    public async Task Generate_ExistingModelGivenTheClassOfAnother_IsRefused()
    {
        _app.WriteSchema("first", DataModelApp.Schema("first", "name"));
        _app.WriteSchema("second", DataModelApp.Schema("second", "name"));
        Completed(await _app.Generate("first", "second"));
        _app.WriteSchema("second", DataModelApp.Schema("first", "name"));
        _app.BackdateFiles();
        var before = _app.Snapshot();

        var model = Assert.Single(Completed(await _app.Generate("second")).Models);

        Assert.Equal(DataModelingErrorCodes.ModelWithTheSameTypeNameExists, model.Error?.Code);
        Assert.Empty(model.Files);
        AssertUnchanged(before, _app.Snapshot());
    }

    [Fact]
    public async Task Generate_DataTypeSharingTheClassWithoutModelFiles_DoesNotBlockTheModel()
    {
        _app.WriteMetadata(
            """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "appLogic": {
                    "classRef": "Altinn.App.Models.model.model"
                  }
                },
                {
                  "id": "copy",
                  "appLogic": {
                    "classRef": "Altinn.App.Models.model.model"
                  }
                }
              ]
            }

            """
        );
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Null(model.Error);
        Assert.True(_app.Exists("App/models/model.cs"));
    }

    [Fact]
    public async Task Generate_RenamedClass_GivesDataTypesSharingTheClassTheNewClassRef()
    {
        WriteMetadataWithSharedClass();
        _app.WriteSchema("main", DataModelApp.Schema("New", "name"));

        var model = Assert.Single(Completed(await _app.Generate("main")).Models);

        Assert.Null(model.Error);
        Assert.Equal(
            new DataModelDataType("main", "Altinn.App.Models.New.New", AppDataTypeChange.Updated),
            model.DataType
        );
        Assert.Equal(
            [new DataModelDataType("copy", "Altinn.App.Models.New.New", AppDataTypeChange.Updated)],
            model.OtherDataTypes
        );
        var copy = DataType(_app.Metadata(), "copy");
        Assert.Equal("Altinn.App.Models.New.New", (string?)copy["appLogic"]?["classRef"]);
        Assert.Equal(false, (bool?)copy["appLogic"]?["autoCreate"]);
        Assert.Equal("kept", (string?)copy["custom"]);
    }

    [Fact]
    public async Task Generate_RenamedClass_LeavesADataTypeWithItsOwnClassFile()
    {
        WriteMetadataWithSharedClass();
        _app.WriteText("App/models/copy.cs", "namespace Altinn.App.Models.Old;\n");
        _app.WriteSchema("main", DataModelApp.Schema("New", "name"));

        var model = Assert.Single(Completed(await _app.Generate("main")).Models);

        Assert.Null(model.Error);
        Assert.Empty(model.OtherDataTypes);
        Assert.Equal("Altinn.App.Models.Old.Old", (string?)DataType(_app.Metadata(), "copy")["appLogic"]?["classRef"]);
    }

    [Fact]
    public async Task Generate_RenamedClass_GivesADataTypeWithOnlyASchemaTheNewClassRef()
    {
        WriteMetadataWithSharedClass();
        _app.WriteSchema("copy", DataModelApp.Schema("Old", "name"));
        _app.WriteSchema("main", DataModelApp.Schema("New", "name"));

        var model = Assert.Single(Completed(await _app.Generate("main")).Models);

        Assert.Null(model.Error);
        Assert.Equal(
            [new DataModelDataType("copy", "Altinn.App.Models.New.New", AppDataTypeChange.Updated)],
            model.OtherDataTypes
        );
        Assert.Equal("Altinn.App.Models.New.New", (string?)DataType(_app.Metadata(), "copy")["appLogic"]?["classRef"]);
    }

    [Fact]
    public async Task Generate_UnchangedClass_ListsNoOtherDataTypes()
    {
        WriteMetadataWithSharedClass();
        _app.WriteSchema("main", DataModelApp.Schema("Old", "name"));

        var model = Assert.Single(Completed(await _app.Generate("main")).Models);

        Assert.Null(model.Error);
        Assert.Equal(AppDataTypeChange.Unchanged, model.DataType?.Status);
        Assert.Empty(model.OtherDataTypes);
    }

    [Fact]
    public async Task DryRun_RenamedClass_ListsTheOtherDataTypesAndWritesNothing()
    {
        WriteMetadataWithSharedClass();
        _app.WriteSchema("main", DataModelApp.Schema("New", "name"));
        _app.BackdateFiles();
        var before = _app.Snapshot();

        var model = Assert.Single(Completed(await _app.DryRun("main")).Models);

        AssertUnchanged(before, _app.Snapshot());
        Assert.Equal(
            [new DataModelDataType("copy", "Altinn.App.Models.New.New", AppDataTypeChange.Updated)],
            model.OtherDataTypes
        );
    }

    [Fact]
    public async Task DryRun_TwoModelsThatSharedAClass_ReportsWhatARunDoes()
    {
        WriteMetadataWithSharedClass();
        _app.WriteSchema("main", DataModelApp.Schema("First", "name"));
        _app.WriteSchema("copy", DataModelApp.Schema("Second", "name"));

        var dryRun = Completed(await _app.DryRun("main", "copy")).Models;
        var run = Completed(await _app.Generate("main", "copy")).Models;

        Assert.Equal(run.Select(Describe), dryRun.Select(Describe));
        Assert.Empty(run[1].OtherDataTypes);
        Assert.Equal(
            "Altinn.App.Models.First.First",
            (string?)DataType(_app.Metadata(), "main")["appLogic"]?["classRef"]
        );
        Assert.Equal(
            "Altinn.App.Models.Second.Second",
            (string?)DataType(_app.Metadata(), "copy")["appLogic"]?["classRef"]
        );
    }

    private void WriteMetadataWithSharedClass() =>
        _app.WriteMetadata(
            """
            {
              "dataTypes": [
                {
                  "id": "main",
                  "appLogic": {
                    "classRef": "Altinn.App.Models.Old.Old"
                  }
                },
                {
                  "id": "copy",
                  "custom": "kept",
                  "appLogic": {
                    "autoCreate": false,
                    "classRef": "Altinn.App.Models.Old.Old"
                  }
                }
              ]
            }

            """
        );

    [Fact]
    public async Task Generate_FlatClassRef_IsKeptWithAFlatNamespace()
    {
        _app.WriteMetadata(
            """
            {
              "dataTypes": [
                {
                  "id": "model",
                  "appLogic": {
                    "classRef": "Altinn.App.Models.model"
                  }
                }
              ]
            }

            """
        );
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        var metadataBefore = _app.ReadBytes(MetadataPath);

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal(
            new DataModelDataType("model", "Altinn.App.Models.model", AppDataTypeChange.Unchanged),
            model.DataType
        );
        Assert.Contains(
            "namespace Altinn.App.Models\n{",
            _app.ReadText("App/models/model.cs"),
            StringComparison.Ordinal
        );
        Assert.Equal(metadataBefore, _app.ReadBytes(MetadataPath));
    }

    [Theory]
    [InlineData("8.12.7", true)]
    [InlineData("[8.12.7]", true)]
    [InlineData("9.0.0", false)]
    [InlineData("10.0.0-preview.1", false)]
    public async Task Generate_NewDataType_DisablesPdfCreationBeforeV9(string version, bool disabled)
    {
        _app.WriteProject(version);
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        Completed(await _app.Generate("model"));

        var dataType = DataType(_app.Metadata(), "model");
        if (disabled)
            Assert.Equal(false, (bool?)dataType["enablePdfCreation"]);
        else
            Assert.False(dataType.ContainsKey("enablePdfCreation"));
    }

    [Fact]
    public async Task Generate_ProjectReferencesToTheAppLibrary_CountAsV9()
    {
        _app.WriteText(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <ProjectReference Include="../../src/Altinn.App.Api/Altinn.App.Api.csproj" />
              </ItemGroup>
            </Project>
            """
        );
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        Completed(await _app.Generate("model"));

        Assert.False(DataType(_app.Metadata(), "model").ContainsKey("enablePdfCreation"));
    }

    [Fact]
    public async Task Generate_RenamedProjectFile_CountsAsV9()
    {
        using var app = new DataModelApp(appLibVersion: null);
        app.WriteText(
            "App/Renamed.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="9.0.0" />
              </ItemGroup>
            </Project>
            """
        );
        app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        Completed(await app.Generate("model"));

        Assert.False(DataType(app.Metadata(), "model").ContainsKey("enablePdfCreation"));
    }

    [Fact]
    public async Task Generate_NoProjectFile_CountsAsBeforeV9()
    {
        using var app = new DataModelApp(appLibVersion: null);
        app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        Completed(await app.Generate("model"));

        Assert.Equal(false, (bool?)DataType(app.Metadata(), "model")["enablePdfCreation"]);
    }

    [Fact]
    public async Task Generate_NullableReferenceTypesSetting_EnablesNullable()
    {
        _app.WriteSettings("""{ "repoType": "App", "UseNullableReferenceTypes": true }""");
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));
        var settingsBefore = _app.ReadBytes(".altinnstudio/settings.json");

        Completed(await _app.Generate("model"));

        Assert.StartsWith(
            "#nullable enable",
            AfterHeader(_app.ReadText("App/models/model.cs")),
            StringComparison.Ordinal
        );
        Assert.Equal(settingsBefore, _app.ReadBytes(".altinnstudio/settings.json"));
    }

    [Fact]
    public async Task Generate_NoSettingsFile_DisablesNullableAndCreatesNoSettings()
    {
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        Completed(await _app.Generate("model"));

        Assert.StartsWith(
            "#nullable disable",
            AfterHeader(_app.ReadText("App/models/model.cs")),
            StringComparison.Ordinal
        );
        Assert.False(Directory.Exists(_app.FullPath(".altinnstudio")));
    }

    [Fact]
    public async Task Generate_ApplicationMetadataLayout_IsKept()
    {
        const string before = """
            {
                "zeta": 1,
                "dataTypes": [
                    {
                        "id": "ref-data-as-pdf",
                        "custom": {
                            "values": [
                                1.50,
                                2
                            ]
                        }
                    }
                ],
                "alpha": "æ <ø> & \"å\""
            }
            """;
        _app.WriteBytes(MetadataPath, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(Crlf(before))]);
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        Completed(await _app.Generate("model"));

        const string after = """
            {
                "zeta": 1,
                "dataTypes": [
                    {
                        "id": "ref-data-as-pdf",
                        "custom": {
                            "values": [
                                1.50,
                                2
                            ]
                        }
                    },
                    {
                        "id": "model",
                        "allowedContentTypes": [
                            "application/xml"
                        ],
                        "appLogic": {
                            "autoCreate": true,
                            "classRef": "Altinn.App.Models.model.model",
                            "allowAnonymousOnStateless": false,
                            "autoDeleteOnProcessEnd": false,
                            "disallowUserCreate": false,
                            "disallowUserDelete": false
                        },
                        "maxCount": 1,
                        "minCount": 1,
                        "enableFileScan": false,
                        "validationErrorOnPendingFileScan": false,
                        "enabledFileAnalysers": [],
                        "enabledFileValidators": []
                    }
                ],
                "alpha": "æ <ø> & \"å\""
            }
            """;
        Assert.Equal(
            [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(Crlf(after))],
            _app.ReadBytes(MetadataPath)
        );
    }

    [Fact]
    public async Task Generate_ApplicationMetadataWithTabsAndFinalNewline_KeepsThem()
    {
        _app.WriteMetadata("{\n\t\"dataTypes\": []\n}\n");
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        Completed(await _app.Generate("model"));

        Assert.StartsWith(
            "{\n\t\"dataTypes\": [\n\t\t{\n\t\t\t\"id\": \"model\",",
            _app.Metadata(),
            StringComparison.Ordinal
        );
        Assert.EndsWith("\n\t]\n}\n", _app.Metadata(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_TwoNewModels_BothAreAddedInOrder()
    {
        _app.WriteSchema("b", DataModelApp.Schema("bee", "name"));
        _app.WriteSchema("a", DataModelApp.Schema("ay", "name"));

        var result = Completed(await _app.Generate("b", "a"));

        Assert.Equal(["b", "a"], result.Models.Select(model => model.Name));
        Assert.All(result.Models, model => Assert.Equal(AppDataTypeChange.Added, model.DataType?.Status));
        Assert.Equal(
            ["ref-data-as-pdf", "b", "a"],
            DataTypes(_app.Metadata()).Select(dataType => (string?)dataType["id"])
        );
    }

    [Fact]
    public async Task Generate_OneFailingModel_DoesNotStopTheOthers()
    {
        _app.WriteSchema("broken", "{ not json");
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        var result = Completed(await _app.Generate("broken", "model"));

        Assert.NotNull(result.Models[0].Error);
        Assert.Null(result.Models[1].Error);
        Assert.True(_app.Exists("App/models/model.cs"));
        Assert.False(_app.Exists("App/models/broken.cs"));
        Assert.Equal(
            ["ref-data-as-pdf", "model"],
            DataTypes(_app.Metadata()).Select(dataType => (string?)dataType["id"])
        );
    }

    [Fact]
    public async Task Generate_DuplicateDataTypeIds_FailsTheModel()
    {
        const string dataType = """{ "id": "model", "appLogic": { "classRef": "Altinn.App.Models.model.model" } }""";
        _app.WriteMetadata($$"""{ "dataTypes": [{{dataType}}, {{dataType}}] }""");
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        var model = Assert.Single(Completed(await _app.Generate("model")).Models);

        Assert.Equal(AppDataModelService.GenerationFailedCode, model.Error?.Code);
        Assert.False(_app.Exists("App/models/model.cs"));
    }

    [Fact]
    public async Task GenerateAll_GeneratesEverySchemaInOrdinalOrder()
    {
        _app.WriteSchema("b", DataModelApp.Schema("bee", "name"));
        _app.WriteSchema("C", DataModelApp.Schema("cee", "name"));
        _app.WriteSchema("a", DataModelApp.Schema("ay", "name"));
        _app.WriteText("App/models/other.json", "{}");
        _app.WriteText("App/models/a.xsd", "<xs:schema />");

        var result = Completed(await _app.GenerateAll());

        Assert.Equal(["C", "a", "b"], result.Models.Select(model => model.Name));
        Assert.All(result.Models, model => Assert.Null(model.Error));
    }

    [Fact]
    public async Task GenerateAll_NoModels_GivesNone()
    {
        Assert.Empty(Completed(await _app.GenerateAll()).Models);
        Directory.CreateDirectory(_app.FullPath("App/models"));
        Assert.Empty(Completed(await _app.GenerateAll()).Models);
    }

    public static TheoryData<string?, string[]?, bool, string> InvalidRequests() =>
        new()
        {
            { "", ["model"], false, "projectFolder is required" },
            { "{root}", null, false, "give data model names or all" },
            { "{root}", [], false, "give data model names or all" },
            { "{root}", ["model"], true, "not both" },
            { "{root}", [""], false, "invalid data model name" },
            { "{root}", ["."], false, "invalid data model name" },
            { "{root}", [".."], false, "invalid data model name" },
            { "{root}", ["a/b"], false, "invalid data model name" },
            { "{root}", ["a\\b"], false, "invalid data model name" },
            { "{root}", ["model.schema.json"], false, "invalid data model name" },
            { "{root}", ["model.xsd"], false, "invalid data model name" },
            { "{root}", ["model.CS"], false, "invalid data model name" },
            { "{root}/missing", ["model"], false, "projectFolder does not exist" },
            { "{root}/App", ["model"], false, "App/config/applicationmetadata.json does not exist" },
        };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Run_InvalidRequest_IsRefused(string? projectFolder, string[]? models, bool all, string message)
    {
        var result = await _app.Run(
            new AppDataModelGenerateRequest(
                projectFolder?.Replace("{root}", _app.Root, StringComparison.Ordinal),
                models,
                all,
                false
            )
        );

        Assert.Equal(AppDataModelGenerateResultKind.Invalid, result.Kind);
        Assert.Contains(message, result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MetadataPath, "[]")]
    [InlineData(MetadataPath, "{ not json")]
    [InlineData(".altinnstudio/settings.json", "{ not json")]
    [InlineData(MetadataPath, """{ "dataTypes": [], "dataTypes": [] }""")]
    [InlineData(MetadataPath, """{ "dataTypes": [{ "id": "a", "id": "b" }] }""")]
    [InlineData(".altinnstudio/settings.json", """{ "repoType": "App", "repoType": "App" }""")]
    [InlineData(".altinnstudio/settings.json", """{ "nested": { "a": 1, "a": 2 } }""")]
    public async Task Run_UnreadableJson_IsRefused(string file, string text)
    {
        _app.WriteText(file, text);
        _app.WriteSchema("model", DataModelApp.Schema("model", "name"));

        var result = await _app.Generate("model");

        Assert.Equal(AppDataModelGenerateResultKind.Invalid, result.Kind);
        Assert.Contains(Path.GetFileName(file), result.Message, StringComparison.Ordinal);
        Assert.False(_app.Exists("App/models/model.cs"));
    }

    private static AppDataModelGenerateResult Completed(AppDataModelGenerateResult result)
    {
        Assert.True(result.Kind == AppDataModelGenerateResultKind.Completed, result.Message);
        return result;
    }

    private static bool TryCreateLink(Action createLink)
    {
        try
        {
            createLink();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Symbolic links cannot be created here: {ex.Message}");
            return false;
        }
    }

    private static bool CanWrite(string path)
    {
        try
        {
            using var stream = File.OpenWrite(path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Describe(DataModelResult model) =>
        $"{model.Name} {model.DataType} {string.Join(", ", model.OtherDataTypes)} {model.Error} "
        + string.Join(", ", model.Files.Select(file => $"{file.Path}={file.Status}"));

    private static void AssertUnchanged(
        Dictionary<string, (byte[] Bytes, DateTime LastWrite)> before,
        Dictionary<string, (byte[] Bytes, DateTime LastWrite)> after
    )
    {
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));
        foreach ((var path, var file) in before)
        {
            Assert.Equal(file.Bytes, after[path].Bytes);
            Assert.True(file.LastWrite == after[path].LastWrite, $"{path} was written");
        }
    }

    private static string AfterHeader(string csharp) =>
        string.Join('\n', csharp.Split('\n').SkipWhile(line => line.StartsWith("//", StringComparison.Ordinal)));

    private static string Crlf(string text) => text.Replace("\n", "\r\n", StringComparison.Ordinal);

    private static IEnumerable<JsonObject> DataTypes(string metadata) =>
        JsonNode.Parse(metadata)?["dataTypes"]?.AsArray().OfType<JsonObject>() ?? [];

    private static JsonObject? TryDataType(string metadata, string id) =>
        DataTypes(metadata).SingleOrDefault(dataType => (string?)dataType["id"] == id);

    private static JsonObject DataType(string metadata, string id) =>
        TryDataType(metadata, id) ?? throw new InvalidOperationException($"no data type {id}");
}
