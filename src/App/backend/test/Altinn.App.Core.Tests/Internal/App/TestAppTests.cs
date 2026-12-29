using System.Text;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Tests.Internal.App;

public class TestAppTests
{
    [Fact]
    public void An_app_without_application_metadata_gets_a_minimal_one()
    {
        var files = TestApp.Files(("options/land.json", "[]")).Load();

        Assert.Equal(TestApp.MinimalApplicationMetadata, Encoding.UTF8.GetString(files.ApplicationMetadata.Span));
        Assert.Equal(["land"], files.GetOptionIds());
    }

    [Fact]
    public void With_and_Without_return_a_new_app_and_leave_the_original_unchanged()
    {
        var app = TestApp.Files(("options/land.json", "[]"));

        var changed = app.With("options/kommuner.json", "[]"u8.ToArray()).Without("options/land.json");

        Assert.Equal(["kommuner"], changed.Load().GetOptionIds());
        Assert.Equal(["land"], app.Load().GetOptionIds());
    }

    [Fact]
    public void An_app_without_the_application_metadata_file_is_refused_like_a_folder()
    {
        var app = TestApp.Files().Without(AppFilesLoader.ApplicationMetadataPath);

        var exception = Assert.Throws<ApplicationConfigException>(() => app.Load());

        Assert.Equal("config/applicationmetadata.json", Assert.Single(exception.Problems).Path);
    }

    [Fact]
    public void WithApplicationMetadata_serializes_the_object_as_the_file()
    {
        var app = TestApp
            .Files()
            .WithApplicationMetadata(
                new ApplicationMetadata("ttd/app")
                {
                    Org = "ttd",
                    DataTypes =
                    [
                        new DataType
                        {
                            Id = "model",
                            AppLogic = new() { ClassRef = "App.Model" },
                        },
                    ],
                }
            );

        var parsed = app.Parse();

        Assert.Equal("ttd/app", parsed.ApplicationMetadata.Id);
        Assert.Equal("App.Model", parsed.ApplicationMetadata.DataTypes["model"].AppLogic?.ClassRef);
        Assert.Contains("\"dataTypes\"", Encoding.UTF8.GetString(app.Load().ApplicationMetadata.Span));
    }

    [Fact]
    public void FromDirectory_reads_the_files_the_app_reads()
    {
        var directory = Directory.CreateTempSubdirectory("TestApp-");
        try
        {
            Directory.CreateDirectory(Path.Join(directory.FullName, "config"));
            Directory.CreateDirectory(Path.Join(directory.FullName, "options"));
            File.WriteAllText(
                Path.Join(directory.FullName, "config", "applicationmetadata.json"),
                """{ "id": "ttd/x", "org": "ttd" }"""
            );
            File.WriteAllText(Path.Join(directory.FullName, "options", "land.json"), "[]");
            File.WriteAllText(Path.Join(directory.FullName, "options", "readme.txt"), "not read");

            var app = TestApp.FromDirectory(directory.FullName);

            Assert.Equal(["config/applicationmetadata.json", "options/land.json"], app.Paths);
            Assert.Equal("ttd/x", app.Parse().ApplicationMetadata.Id);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
