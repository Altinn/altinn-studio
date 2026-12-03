using System.Text;
using Altinn.Studio.StudioctlServer.Studioctl.DataModels;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.DataModels;

/// <summary>
/// A temporary app with application metadata, a project file and data model schemas, and the service that
/// generates its data models.
/// </summary>
internal sealed class DataModelApp : IDisposable
{
    public const string DefaultMetadata = """
        {
          "id": "ttd/app",
          "org": "ttd",
          "dataTypes": [
            {
              "id": "ref-data-as-pdf",
              "allowedContentTypes": [
                "application/pdf"
              ]
            }
          ]
        }

        """;

    private static readonly UTF8Encoding _utf8WithoutBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TempAppFolder _folder = new();
    private readonly AppDataModelService _service = new();

    public DataModelApp(string? appLibVersion = "9.0.0", string metadata = DefaultMetadata)
    {
        if (appLibVersion is not null)
            WriteProject(appLibVersion);
        WriteMetadata(metadata);
    }

    public string Root => _folder.Root;

    /// <summary>
    /// A JSON schema in the form Designer gives a new data model, with string properties.
    /// </summary>
    public static string Schema(string rootElement, params string[] properties)
    {
        var propertyLines = properties.Select(property => $"    \"{property}\": {{ \"type\": \"string\" }}");
        return "{\n"
            + "  \"$schema\": \"https://json-schema.org/draft/2020-12/schema\",\n"
            + "  \"type\": \"object\",\n"
            + $"  \"@xsdRootElement\": \"{rootElement}\",\n"
            + "  \"properties\": {\n"
            + string.Join(",\n", propertyLines)
            + "\n  }\n"
            + "}\n";
    }

    public void WriteProject(string appLibVersion) =>
        _folder.Write(
            "App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="{appLibVersion}" />
              </ItemGroup>
            </Project>
            """
        );

    public void WriteMetadata(string metadata) => WriteText("App/config/applicationmetadata.json", metadata);

    public void WriteSchema(string name, string schema) => WriteText($"App/models/{name}.schema.json", schema);

    public void WriteSettings(string settings) => WriteText(".altinnstudio/settings.json", settings);

    public void WriteText(string relativePath, string text) => WriteBytes(relativePath, _utf8WithoutBom.GetBytes(text));

    public void WriteBytes(string relativePath, byte[] bytes)
    {
        var path = FullPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? Root);
        File.WriteAllBytes(path, bytes);
    }

    public string FullPath(string relativePath) => Path.Combine(Root, relativePath);

    public bool Exists(string relativePath) => File.Exists(FullPath(relativePath));

    public string ReadText(string relativePath) => _utf8WithoutBom.GetString(ReadBytes(relativePath));

    public byte[] ReadBytes(string relativePath) => File.ReadAllBytes(FullPath(relativePath));

    public string Metadata() => ReadText("App/config/applicationmetadata.json");

    /// <summary>
    /// Every file in the app with its bytes and last write time, to show that a run wrote nothing.
    /// </summary>
    public Dictionary<string, (byte[] Bytes, DateTime LastWrite)> Snapshot() =>
        Directory
            .EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetRelativePath(Root, path),
                path => (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path)),
                StringComparer.Ordinal
            );

    /// <summary>
    /// Sets every file's last write time to a fixed time in the past, so that a write shows in the time even on a file
    /// system with coarse time stamps.
    /// </summary>
    public void BackdateFiles()
    {
        foreach (var path in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(path, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    public Task<AppDataModelGenerateResult> Generate(params string[] models) =>
        Run(new AppDataModelGenerateRequest(Root, models, All: false, DryRun: false));

    public Task<AppDataModelGenerateResult> DryRun(params string[] models) =>
        Run(new AppDataModelGenerateRequest(Root, models, All: false, DryRun: true));

    public Task<AppDataModelGenerateResult> GenerateAll() =>
        Run(new AppDataModelGenerateRequest(Root, null, All: true, DryRun: false));

    public Task<AppDataModelGenerateResult> Run(AppDataModelGenerateRequest request) =>
        _service.GenerateAsync(request, TestContext.Current.CancellationToken);

    public void Dispose()
    {
        _service.Dispose();
        _folder.Dispose();
    }
}
