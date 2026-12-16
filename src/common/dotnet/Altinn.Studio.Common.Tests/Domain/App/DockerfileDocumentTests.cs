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
        var dockerfile = Dockerfile.Read(document);
        Assert.Equal(4, dockerfile.BaseImages.Count);
        Assert.Equal(
            [
                (2, "mcr.microsoft.com/dotnet/sdk", "8.0-alpine"),
                (4, "mcr.microsoft.com/dotnet/aspnet", "8.0-alpine@sha256:abc123"),
                (5, "localhost:5000/tools/helper", "1.2"),
                (6, "scratch", null),
            ],
            dockerfile.BaseImages.Select(image => (image.Entry.Line, image.Repository, image.Tag))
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
        foreach (var image in Dockerfile.Read(document).BaseImages)
        {
            writer.SetTag(image.Entry, "11.0-alpine");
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
        Assert.True(FormsTextResourcesDocument.TryParse(TextContent.From("{}"), out var other, out _));
        Assert.Throws<ArgumentException>(() => new DockerfileWriter(other.Edit()));

        var first = Document("FROM mcr.microsoft.com/dotnet/sdk:8.0\n");
        var second = Document("FROM mcr.microsoft.com/dotnet/sdk:8.0\n");
        var writer = new DockerfileWriter(first.Edit());
        Assert.Throws<ArgumentException>(() => writer.SetTag(Assert.Single(second.BaseImages), "11.0-alpine"));
    }
}
