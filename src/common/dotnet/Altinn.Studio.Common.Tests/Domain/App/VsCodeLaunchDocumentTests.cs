using System;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class VsCodeLaunchDocumentTests
{
    private static VsCodeLaunchDocument Document(string text)
    {
        Assert.True(VsCodeLaunchDocument.TryParse(TextContent.From(text), out var document, out var error));
        Assert.Null(error);
        return document;
    }

    [Fact]
    public void ReadsAndUpdatesProgramPathsWhilePreservingCommentsAndTrailingCommas()
    {
        const string input = """
            {
                // VS Code launch config
                "version": "0.2.0",
                "configurations": [
                    {
                        "name": ".NET Core Launch (web)",
                        /* "commented": "Altinn.App.dll", */
                        "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.App.dll",
                        "windows": {
                            "program": "${workspaceFolder}\\App\\bin\\Debug\\net8.0\\Altinn.App.dll",
                        },
                    },
                    {
                        "name": ".NET Core Attach",
                    },
                ]
            }
            """;

        var document = Document(input);
        Assert.Empty(document.Problems);
        var launch = VsCodeLaunch.Read(document);
        Assert.Equal(
            [
                "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.App.dll",
                "${workspaceFolder}\\App\\bin\\Debug\\net8.0\\Altinn.App.dll",
            ],
            launch.Programs.Select(program => program.Path)
        );

        var edit = document.Edit();
        var writer = new VsCodeLaunchWriter(edit);
        foreach (var program in launch.Programs)
        {
            writer.SetProgram(program.Entry, program.Path.Replace("Altinn.App.dll", "Altinn.Application.dll"));
        }

        Assert.Equal(
            """
            {
                // VS Code launch config
                "version": "0.2.0",
                "configurations": [
                    {
                        "name": ".NET Core Launch (web)",
                        /* "commented": "Altinn.App.dll", */
                        "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.Application.dll",
                        "windows": {
                            "program": "${workspaceFolder}\\App\\bin\\Debug\\net8.0\\Altinn.Application.dll",
                        },
                    },
                    {
                        "name": ".NET Core Attach",
                    },
                ]
            }
            """,
            edit.ToContent().Value
        );
    }

    [Fact]
    public void SupportsRootProgramProperty()
    {
        var document = Document("""{ "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.App.dll" }""");
        var launch = VsCodeLaunch.Read(document);
        var program = Assert.Single(launch.Programs);

        var edit = document.Edit();
        new VsCodeLaunchWriter(edit).SetProgram(
            program.Entry,
            "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.Application.dll"
        );

        Assert.Equal(
            """{ "program": "${workspaceFolder}/App/bin/Debug/net8.0/Altinn.Application.dll" }""",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void ReportsProblemsWhenConfigurationsIsRepeatedOrNotAnArray()
    {
        Assert.Equal(AppFileProblemKind.WrongType, Assert.Single(Document("""{"configurations": {}}""").Problems).Kind);
        Assert.Equal(
            AppFileProblemKind.Repeated,
            Assert.Single(Document("""{"configurations": [], "configurations": []}""").Problems).Kind
        );
    }

    [Fact]
    public void RejectsInvalidJsonOrNonUtf8()
    {
        Assert.False(VsCodeLaunchDocument.TryParse([0x7B, 0xFF, 0x7D], out _, out var error));
        Assert.IsType<AppFileError.NotUtf8>(error);

        Assert.False(VsCodeLaunchDocument.TryParse(TextContent.From("["), out _, out error));
        Assert.IsType<AppFileError.NotJson>(error);

        Assert.False(VsCodeLaunchDocument.TryParse(TextContent.From("[]"), out _, out error));
        Assert.IsType<AppFileError.NotAnObject>(error);
    }

    [Fact]
    public void AWriterWritesOnlyIntoItsOwnDocument()
    {
        Assert.True(FormsTextResourcesDocument.TryParse(TextContent.From("{}"), out var other, out _));
        Assert.Throws<ArgumentException>(() => new VsCodeLaunchWriter(other.Edit()));

        var first = Document("""{"program": "a"}""");
        var second = Document("""{"program": "b"}""");
        var writer = new VsCodeLaunchWriter(first.Edit());
        Assert.Throws<ArgumentException>(() => writer.SetProgram(Assert.Single(second.Programs), "c"));
    }
}
