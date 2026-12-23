using System;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class DockerfileDocumentTests
{
    private static DockerfileDocument Document(string text)
    {
        Assert.True(DockerfileDocument.TryParse(TextContent.From(text), out var document, out var error));
        Assert.Null(error);
        return document;
    }

    [Fact]
    public void ReadsFromBaseImagesWithRepositoriesTagsAndLineNumbers()
    {
        var document = Document(
            """
            # Build stage
            FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build
            WORKDIR /src
            FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine@sha256:abc123 AS final
            FROM localhost:5000/tools/helper:1.2
            FROM scratch
            """
        );

        Assert.Empty(document.Problems);
        Assert.Equal(4, document.BaseImages.Count);
        Assert.Equal(
            [
                (2, "mcr.microsoft.com/dotnet/sdk", "8.0-alpine"),
                (4, "mcr.microsoft.com/dotnet/aspnet", "8.0-alpine@sha256:abc123"),
                (5, "localhost:5000/tools/helper", "1.2"),
                (6, "scratch", null),
            ],
            document.BaseImages.Select(image => (image.Line, image.Repository, image.Tag))
        );
    }

    [Fact]
    public void RejectsInvalidUtf8()
    {
        Assert.False(DockerfileDocument.TryParse([0x46, 0xFF, 0x0A], out var document, out var error));
        Assert.Null(document);
        Assert.IsType<AppFileError.NotUtf8>(error);
    }

    [Fact]
    public void SetTagReplacesOnlyTheTagAndPreservesBomLineEndingsAndRestOfFile()
    {
        const string text =
            "FROM mcr.microsoft.com/dotnet/sdk:8.0-alpine AS build\r\n"
            + "# keep comment\r\n"
            + "FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine@sha256:deadbeef";
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)];
        Assert.True(DockerfileDocument.TryParse(bytes, out var document, out _));

        var edit = document.Edit();
        var writer = new DockerfileWriter(edit);
        foreach (var image in document.BaseImages)
        {
            writer.SetTag(image, "11.0-alpine");
        }

        var updated = edit.ToContent();
        Assert.True(updated.HasBom);
        Assert.Equal(
            "FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\r\n"
                + "# keep comment\r\n"
                + "FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine",
            updated.Value
        );
    }

    [Fact]
    public void SettingTheSameTagChangesNothing()
    {
        var document = Document("FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\n");
        var edit = document.Edit();
        var writer = new DockerfileWriter(edit);
        writer.SetTag(Assert.Single(document.BaseImages), "11.0-alpine");

        Assert.Same(document.Content, edit.ToContent());
    }

    [Fact]
    public void SettingATagOnAnUntaggedImageAddsTheTag()
    {
        var document = Document("FROM mcr.microsoft.com/dotnet/sdk AS build\n");
        var edit = document.Edit();
        new DockerfileWriter(edit).SetTag(Assert.Single(document.BaseImages), "11.0-alpine");

        Assert.Equal("FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build\n", edit.ToContent().Value);
    }

    [Fact]
    public void ReplaceFileReferenceReplacesBoundedOccurrencesAndLeavesLongerNamesAlone()
    {
        var document = Document(
            "FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final\n"
                + "COPY Altinn.App.Core.dll .\n"
                + "ENTRYPOINT [\"dotnet\", \"Altinn.App.dll\"]\n"
                + "CMD dotnet /app/Altinn.App.dll"
        );
        var edit = document.Edit();
        var writer = new DockerfileWriter(edit);

        Assert.True(writer.ReplaceFileReference("Altinn.App.dll", "Altinn.Application.dll"));
        Assert.Equal(
            "FROM mcr.microsoft.com/dotnet/aspnet:8.0-alpine AS final\n"
                + "COPY Altinn.App.Core.dll .\n"
                + "ENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n"
                + "CMD dotnet /app/Altinn.Application.dll",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void ReplaceFileReferenceReturnsFalseWhenNothingMatches()
    {
        var document = Document("ENTRYPOINT [\"dotnet\", \"Altinn.Application.dll\"]\n");
        var edit = document.Edit();

        Assert.False(new DockerfileWriter(edit).ReplaceFileReference("Altinn.App.dll", "Altinn.Application.dll"));
        Assert.Same(document.Content, edit.ToContent());
    }

    [Fact]
    public void AWriterWritesOnlyIntoItsOwnDockerfileDocument()
    {
        Assert.True(FormsTextResourcesDocument.TryParse(TextContent.From("{}").Encode(), out var other, out _));
        Assert.Throws<ArgumentException>(() => new DockerfileWriter(other.Edit()));

        var first = Document("FROM mcr.microsoft.com/dotnet/sdk:8.0\n");
        var second = Document("FROM mcr.microsoft.com/dotnet/sdk:8.0\n");
        var writer = new DockerfileWriter(first.Edit());
        Assert.Throws<ArgumentException>(() => writer.SetTag(Assert.Single(second.BaseImages), "11.0-alpine"));
    }

    [Fact]
    public void ReadsInstructionsAsOneLineEachWithoutCommentsOrBlankLines()
    {
        var document = Document(
            "# syntax\n\n  run apk add \\\n    # a comment inside\n\t--no-cache   npm\r\nUSER dotnet\n"
        );

        Assert.Equal(
            [
                ("RUN", "run apk add --no-cache npm", "apk add --no-cache npm", 3, 5),
                ("USER", "USER dotnet", "dotnet", 6, 6),
            ],
            document.Instructions.Select(i => (i.Keyword, i.Text, i.Arguments, i.Line, i.LastLine))
        );
    }

    [Fact]
    public void ReadsStagesWithTheirImagesNamesAndInstructions()
    {
        var document = Document(
            """
            ARG VERSION=8.0
            FROM --platform=linux/amd64 mcr.microsoft.com/dotnet/sdk:8.0-alpine@sha256:abc AS build
            WORKDIR /src
            FROM mcr.microsoft.com/dotnet/aspnet@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9
            ENTRYPOINT ["dotnet", "Altinn.Application.dll"]
            FROM localhost:5000/tools/helper:1.2 as tools
            """
        );

        Assert.Equal(
            [
                ("mcr.microsoft.com/dotnet/sdk:8.0-alpine@sha256:abc", "mcr.microsoft.com/dotnet/sdk", "build", 1),
                ("mcr.microsoft.com/dotnet/aspnet@sha256:def", "mcr.microsoft.com/dotnet/aspnet", null, 1),
                ("localhost:5000/tools/helper:1.2", "localhost:5000/tools/helper", "tools", 0),
            ],
            document.Stages.Select(stage => (stage.Image, stage.Repository, stage.Name, stage.Instructions.Count))
        );
        Assert.Null(document.Stages[0].BaseImage);
        Assert.Equal(4, document.Stages[1].BaseImage?.Line);
    }

    [Fact]
    public void ReplacesAnInstructionAndKeepsItsIndentationAndLineBreak()
    {
        var document = Document("FROM a AS build\r\n  RUN apk add \\\r\n    npm\r\nUSER dotnet\r\n");
        var edit = document.Edit();

        new DockerfileWriter(edit).ReplaceInstruction(document.Instructions[1], "RUN apt-get install npm");

        Assert.Equal("FROM a AS build\r\n  RUN apt-get install npm\r\nUSER dotnet\r\n", Text(edit));
    }

    [Fact]
    public void RemovesInstructionsWithTheCommentsAboveAndLeavesOneBlankLineWhereTheyWere()
    {
        var document = Document(
            """
            FROM a
            COPY . .

            # who runs it
            # and why
            RUN addgroup dotnet

            # time zones
            RUN apk add tzdata

            USER dotnet

            ENTRYPOINT ["dotnet"]


            CMD ["x"]
            """
        );
        var edit = document.Edit();

        new DockerfileWriter(edit).RemoveInstructions(document.Instructions.Where(i => i.Keyword is "RUN" or "USER"));

        Assert.Equal(
            """
            FROM a
            COPY . .

            ENTRYPOINT ["dotnet"]


            CMD ["x"]
            """,
            Text(edit)
        );
    }

    private static string Text(AppFileEdit edit) => edit.ToContent().Value;
}
