using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class LaunchSettingsDocumentTests
{
    private static LaunchSettingsDocument Document(string text)
    {
        Assert.True(LaunchSettingsDocument.TryParse(TextContent.From(text), out var document, out _));
        return document;
    }

    private static string Write(string text, System.Action<LaunchSettingsDocument, LaunchSettingsWriter> write)
    {
        var document = Document(text);
        var edit = document.Edit();
        write(document, new LaunchSettingsWriter(edit));
        return edit.ToContent().Value;
    }

    [Fact]
    public void ADocumentGivesTheProfilesAsPlacesInTheOrderTheyAreWritten()
    {
        var document = Document(
            """
            {
              "profiles": {
                "IIS Express": { "commandName": "IISExpress" },
                "AppRef": {
                  "commandName": "Project"
                }
              }
            }
            """
        );

        Assert.Empty(document.Problems);
        Assert.Equal(["IIS Express", "AppRef"], document.Profiles.Select(profile => profile.Name));
        Assert.Equal([3, 4], document.Profiles.Select(profile => profile.Range.Start.Line));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"profiles":null}""")]
    [InlineData("""{"profiles":{}}""")]
    [InlineData("""{"Profiles":{"App":{}}}""")]
    public void ADocumentWithoutProfilesThatDotnetRunReadsHasNoneAndNoProblem(string text)
    {
        var document = Document(text);

        Assert.Empty(document.Profiles);
        Assert.Empty(document.Problems);
    }

    [Theory]
    [InlineData("""{"profiles":{},"profiles":{}}""", nameof(AppFileProblemKind.Repeated))]
    [InlineData("""{"profiles":[]}""", nameof(AppFileProblemKind.WrongType))]
    public void ProfilesThatCannotBeFoundAreAProblemOfTheDocument(string text, string kind)
    {
        var document = Document(text);

        Assert.Empty(document.Profiles);
        var problem = Assert.Single(document.Problems);
        Assert.Equal((kind, "/profiles"), (problem.Kind.ToString(), problem.Path));
    }

    [Fact]
    public void AFileThatIsNotAJsonObjectHasNoDocument()
    {
        Assert.False(LaunchSettingsDocument.TryParse(TextContent.From("[]"), out _, out var notObject));
        Assert.IsType<AppFileError.NotAnObject>(notObject);
        Assert.False(LaunchSettingsDocument.TryParse(TextContent.From("{"), out _, out var notJson));
        Assert.IsType<AppFileError.NotJson>(notJson);
    }

    [Fact]
    public void AProfileIsFoundByItsNameIgnoringCaseAsDotnetRunFindsIt()
    {
        var document = Document("""{"profiles":{"App":{},"AppRef":{},"app":{}}}""");

        Assert.Equal(["App", "app"], document.Named("APP").Select(profile => profile.Name));
        Assert.Empty(document.Named("Other"));
    }

    [Theory]
    [InlineData("""{"commandName":"Project","dotnetRunMessages":true}""", "Project", true)]
    [InlineData("""{"commandName":"IISExpress","dotnetRunMessages":false}""", "IISExpress", false)]
    [InlineData("""{}""", null, null)]
    [InlineData("""{"commandName":null}""", null, null)]
    [InlineData("""{"CommandName":7,"DotnetRunMessages":"yes"}""", null, null)]
    public void AProfileParsesIntoHowItStartsTheApp(string profile, string? command, bool? messages)
    {
        var document = Document($$$"""{"profiles":{"App":{{{profile}}}}}""");

        Assert.True(new LaunchSettingsParser(document).TryParse(document.Profiles[0], out var parsed, out _));
        Assert.Equal((command, messages), (parsed.CommandName, parsed.DotNetRunMessages));
    }

    [Theory]
    [InlineData("""7""", nameof(AppFileProblemKind.WrongType), "/profiles/a~1b")]
    [InlineData("""{"commandName":7}""", nameof(AppFileProblemKind.WrongType), "/profiles/a~1b/commandName")]
    [InlineData(
        """{"commandName":"a","commandName":"b"}""",
        nameof(AppFileProblemKind.Repeated),
        "/profiles/a~1b/commandName"
    )]
    [InlineData(
        """{"dotnetRunMessages":null}""",
        nameof(AppFileProblemKind.WrongType),
        "/profiles/a~1b/dotnetRunMessages"
    )]
    [InlineData(
        """{"dotnetRunMessages":"true"}""",
        nameof(AppFileProblemKind.WrongType),
        "/profiles/a~1b/dotnetRunMessages"
    )]
    public void AProfileThatDoesNotParseGivesAProblemAndDoesNotKeepTheOthersBack(
        string profile,
        string kind,
        string path
    )
    {
        var document = Document("""{"profiles":{"first":{},"a/b":""" + profile + ""","last":{}}}""");
        var parser = new LaunchSettingsParser(document);

        Assert.False(parser.TryParse(document.Profiles[1], out _, out var problem));
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
        Assert.True(parser.TryParse(document.Profiles[0], out _, out _));
        Assert.True(parser.TryParse(document.Profiles[2], out _, out _));
    }

    [Theory]
    [InlineData("""{"iisSettings":{},"profiles":{}}""", """{"profiles":{}}""", true)]
    [InlineData("""{"profiles":{},"IisSettings":{}}""", """{"profiles":{},"IisSettings":{}}""", false)]
    public void TheSettingsOfIisExpressAreRemoved(string text, string expected, bool removed)
    {
        bool written = false;

        Assert.Equal(expected, Write(text, (_, writer) => written = writer.RemoveIisSettings()));
        Assert.Equal(removed, written);
    }

    [Fact]
    public void AProfileIsRenamedAndChangedInsideBesideAProfileBeingRemoved()
    {
        const string text = """
            {
              "profiles": {
                "IIS Express": {
                  "commandName": "IISExpress"
                },
                "AppRef": {
                  "commandName": "Project",
                  "applicationUrl": "http://localhost:5005",
                  "launchBrowser": false
                }
              }
            }
            """;

        string written = Write(
            text,
            (document, writer) =>
            {
                writer.Remove(document.Profiles[0]);
                writer.SetName(document.Profiles[1], "App");
                Assert.True(writer.RemoveApplicationUrl(document.Profiles[1]));
                writer.SetDotNetRunMessages(document.Profiles[1], true);
            }
        );

        Assert.Equal(
            """
            {
              "profiles": {
                "App": {
                  "commandName": "Project",
                  "dotnetRunMessages": true,
                  "launchBrowser": false
                }
              }
            }
            """,
            written
        );
    }

    [Theory]
    [InlineData("""{"dotnetRunMessages":false}""", """{"dotnetRunMessages":true}""")]
    [InlineData("""{"dotnetRunMessages" : true}""", """{"dotnetRunMessages" : true}""")]
    public void WhetherDotnetRunSaysWhatItDoesIsSet(string profile, string expected)
    {
        string written = Write(
            $$$"""{"profiles":{"App":{{{profile}}}}}""",
            (document, writer) => writer.SetDotNetRunMessages(document.Profiles[0], true)
        );

        Assert.Equal($$$"""{"profiles":{"App":{{{expected}}}}}""", written);
    }

    [Fact]
    public void AProfileWithoutAnApplicationUrlIsLeftAsItIs()
    {
        const string text = """{"profiles":{"App":{"ApplicationUrl":"http://localhost"}}}""";

        Assert.Equal(
            text,
            Write(text, (document, writer) => Assert.False(writer.RemoveApplicationUrl(document.Profiles[0])))
        );
    }

    private const string Added =
        "\"profiles\": {\n"
        + "    \"App\": {\n"
        + "      \"commandName\": \"Project\",\n"
        + "      \"dotnetRunMessages\": true,\n"
        + "      \"launchBrowser\": false,\n"
        + "      \"environmentVariables\": {\n"
        + "        \"ASPNETCORE_ENVIRONMENT\": \"Development\"\n"
        + "      }\n"
        + "    }\n"
        + "  }";

    [Theory]
    [InlineData("{}\n")]
    [InlineData("{\n  \"profiles\": null\n}\n")]
    [InlineData("{\n  \"profiles\": {}\n}\n")]
    [InlineData("{\n  \"profiles\": {\n    \"IIS Express\": {\n      \"commandName\": \"IISExpress\"\n    }\n  }\n}\n")]
    public void AProjectProfileIsAddedWhereverTheFileHasRoomForIt(string text)
    {
        string written = Write(
            text,
            (document, writer) =>
            {
                foreach (var profile in document.Profiles)
                {
                    writer.Remove(profile);
                }

                writer.AddProjectProfile("App", "Development");
            }
        );

        Assert.Equal("{\n  " + Added + "\n}\n", written);
    }

    [Fact]
    public void AProjectProfileIsAddedAfterTheOtherSettings()
    {
        string written = Write("{\n  \"other\": 1\n}", (_, writer) => writer.AddProjectProfile("App", "Development"));

        Assert.Equal("{\n  \"other\": 1,\n  " + Added + "\n}", written);
    }
}
