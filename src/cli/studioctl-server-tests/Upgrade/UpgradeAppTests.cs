using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class UpgradeAppTests
{
    [Fact]
    public async Task AnAppNeverBorrowsDocumentsFromItsParentRepository()
    {
        using var app = new TempAppFolder();
        var files = TestApp
            .MinimalV8()
            .WithFile(AppPaths.ProjectRelative(AppPaths.Metadata), TaskBindingApps.Legacy.ReadBytes(AppPaths.Metadata))
            .WithFile(AppPaths.ProjectRelative(AppPaths.Process), "unrelated")
            .WithFile(AppPaths.ProjectRelative(AppPaths.Policy), "unrelated")
            .WithFile(AppPaths.ProjectRelative(AppPaths.Texts) + "/resource.nb.json", "unrelated")
            .WithFile(AppPaths.ProjectRelative(AppPaths.LayoutSets), "unrelated");
        app.WriteRepository(files);
        var token = TestContext.Current.CancellationToken;

        var bindings = app.App.ReadBindings();
        Assert.Null(bindings.Metadata);
        Assert.Null(bindings.Process);
        Assert.Null(await app.App.Read(AppPaths.Metadata, token));
        Assert.False(app.App.Exists(AppPath.Parse(AppPaths.Policy)));
        Assert.Null(AppTextResources.ResolveTextsDirectory(app.App));
        Assert.Null(new TaskUiSettings(app.App).UiPath);

        var report = new UpgradeReport();
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var result = await OfflineUpgrade.Run(workspace, report, token);
        Assert.True(result is UpgradeOutcome.Completed or UpgradeOutcome.Manual);
        Assert.DoesNotContain(report.Findings, finding => finding.RuleId == "app.dataTypeTaskIds");
        Assert.DoesNotContain(
            workspace.InspectCandidate(token).Changes,
            change => change.Path == AppPaths.ProjectRelative(AppPaths.Metadata) || change.Path == AppPaths.Metadata
        );
    }

    [Fact]
    public async Task BindingsAndEditsReflectCurrentMetadataBytes()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        var path = AppPaths.ProjectRelative(AppPaths.Metadata);
        const string source = """{"dataTypes":[{"id":"first","taskId":"A"}]}""";
        var file = app.Write(path, source);
        var before = Assert.IsType<AppFile>(await app.App.Read(AppPaths.Metadata, token));
        var bindings = app.App.ReadBindings();
        Assert.Equal(before.RelativePath, bindings.Metadata?.Value);
        Assert.Null(bindings.CheckDefaultDataType(null, "first"));

        // Neither size nor timestamp can hide a byte change.
        var timestamp = File.GetLastWriteTimeUtc(file);
        app.Write(path, source.Replace("first", "other", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(file, timestamp);
        var after = app.App.ReadBindings();
        var current = Assert.IsType<AppFile>(await app.App.Read(AppPaths.Metadata, token));
        Assert.Equal(current.RelativePath, after.Metadata?.Value);
        Assert.Equal(V9UiBindingIssue.UndeclaredDataType, after.CheckDefaultDataType(null, "first"));
        Assert.Null(after.CheckDefaultDataType(null, "other"));
        Assert.Null(bindings.CheckDefaultDataType(null, "first"));
        var result = DataTypeTaskIdsMigration.Plan(current);
        Assert.Equal(current.Path, Assert.Single(result.Edits).Path);
        var location = Assert.Single(Assert.Single(result.Findings).Evidence);
        Assert.Equal(current.Path, location.Path);
        Assert.Equal("other", location.Symbol);

        File.Delete(file);
        Assert.Null(await app.App.Read(AppPaths.Metadata, token));
        Assert.Null(app.App.ReadBindings().Metadata);
        app.WriteBytes(path, [0xFF]);
        Assert.Equal(V9UiBindingIssue.MetadataUnavailable, app.App.ReadBindings().CheckDefaultDataType(null, "other"));
    }

    [Fact]
    public async Task ReadCreatesRevisionCheckedReplaceAndDeleteEdits()
    {
        using var app = new TempAppFolder();
        var token = TestContext.Current.CancellationToken;
        Assert.Null(await app.App.Read(AppPaths.Dockerfile, token));

        app.Write("../Dockerfile", "FROM mcr.microsoft.com/dotnet/sdk:8.0\n");
        var file = Assert.IsType<AppFile>(await app.App.Read(AppPaths.Dockerfile, token));
        Assert.Equal(AppPaths.Dockerfile, file.RelativePath);
        Assert.True(file.TryAsText(out var doc));
        Assert.Equal("FROM mcr.microsoft.com/dotnet/sdk:8.0\n", doc.Text);
        Assert.Equal(UpgradeEvidence.File(AppPaths.Dockerfile, 1, "FROM"), file.Evidence(1, "FROM"));

        var replace = Assert.IsType<WorkspaceEdit.WriteFile>(
            doc.ReplaceVerbatim("FROM mcr.microsoft.com/dotnet/sdk:11.0\n")
        );
        var stale = Assert.IsType<WorkspaceEdit.WriteFile>(
            doc.ReplaceVerbatim("FROM mcr.microsoft.com/dotnet/sdk:9.0\n")
        );
        UpgradeWorkspace.ApplyDirect(app.Root, [replace]);
        Assert.Equal("FROM mcr.microsoft.com/dotnet/sdk:11.0\n", app.Read("../Dockerfile"));
        Assert.Throws<IOException>(() => UpgradeWorkspace.ApplyDirect(app.Root, [stale]));

        var updated = Assert.IsType<AppFile>(await app.App.Read(AppPaths.Dockerfile, token));
        UpgradeWorkspace.ApplyDirect(app.Root, [updated.Delete()]);
        Assert.Null(await app.App.Read(AppPaths.Dockerfile, token));

        UpgradeWorkspace.ApplyDirect(
            app.Root,
            [app.App.CreateText(AppPath.Parse(AppPaths.Dockerfile), "FROM scratch\n")]
        );
        var recreated = Assert.IsType<AppFile>(await app.App.Read(AppPaths.Dockerfile, token));
        Assert.True(recreated.TryAsText(out var recreatedDoc));
        Assert.Equal("FROM scratch\n", recreatedDoc.Text);
    }

    [Fact]
    public void UpgradeAppWrapsDomainDescriptionAndFiles()
    {
        using var folder = new TempAppFolder();
        folder.WriteRepository(TestApp.MinimalV8());
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(folder.Root, token);

        var fromWorkspace = UpgradeApp.From(workspace);
        Assert.Same(workspace.Source.Description, fromWorkspace.Description);
        Assert.Equal(Path.Combine(workspace.Root, "App", "App.csproj"), fromWorkspace.ProjectFile);

        var standalone = UpgradeApp.Open(folder.Root);
        Assert.IsType<ProjectDescription.WellFormed>(standalone.Description.AppProject);
    }

    [Fact]
    public void MatchExternalPathsMatchesCaseVariationsWhenCaseInsensitive()
    {
        using var folder = new TempAppFolder();
        folder.Write("Source.cs", "class Source { }");
        var source = AppPath.Parse("App/Source.cs");
        var varied = Path.Join(folder.Root, "app", "SOURCE.cs");

        var caseInsensitive = UpgradeApp.Open(folder.Root, caseInsensitive: true);
        var matches = caseInsensitive.MatchExternalPaths([source], [varied], static path => path);
        var match = Assert.Single(matches);
        Assert.Equal(source, match.Key);
        Assert.Equal(varied, match.Value);

        var caseSensitive = UpgradeApp.Open(folder.Root, caseInsensitive: false);
        Assert.Empty(caseSensitive.MatchExternalPaths([source], [varied], static path => path));

        // On case-sensitive filesystems, distinct files differing only in case are still never merged.
        var lower = Path.Join(folder.Root, "App", "source.cs");
        if (!File.Exists(lower))
        {
            folder.Write("source.cs", "class Lower { }");
            Assert.Empty(caseInsensitive.MatchExternalPaths([source], [lower], static path => path));
        }
    }

    [Fact]
    public void TryToAppPathMatchesCaseInsensitivelyAndRejectsPathsOutsideRoot()
    {
        using var folder = new TempAppFolder();
        folder.Write("config/ApplicationMetadata.json", "{}");
        var caseInsensitive = UpgradeApp.Open(folder.Root, caseInsensitive: true);
        var caseSensitive = UpgradeApp.Open(folder.Root, caseInsensitive: false);
        var expected = AppPath.Parse("App/config/ApplicationMetadata.json");

        var swappedRoot = SwapAsciiCase(folder.Root);
        var variedRootTarget = Path.Join(swappedRoot, "App", "config", "ApplicationMetadata.json");
        Assert.Equal(expected, caseInsensitive.TryToAppPath(variedRootTarget));
        if (!string.Equals(swappedRoot, folder.Root, StringComparison.Ordinal))
            Assert.Null(caseSensitive.TryToAppPath(variedRootTarget));

        var variedRelativeTarget = Path.Join(folder.Root, "app", "config", "applicationmetadata.json");
        Assert.Equal(expected, caseInsensitive.TryToAppPath(variedRelativeTarget));

        Assert.Null(caseInsensitive.TryToAppPath(folder.Root));
        Assert.Null(caseInsensitive.TryToAppPath(""));
        Assert.Null(caseInsensitive.TryToAppPath(Path.Join(folder.Root, "..", "outside.json")));
        Assert.Null(
            caseInsensitive.TryToAppPath(
                Path.Join(Path.TrimEndingDirectorySeparator(folder.Root) + "-sibling", "App", "Program.cs")
            )
        );
        if (Path.GetDirectoryName(folder.Root) is { } parent)
            Assert.Null(caseInsensitive.TryToAppPath(parent));

        static string SwapAsciiCase(string value) => new string(value.Select(SwapChar).ToArray());

        static char SwapChar(char c)
        {
            if (!char.IsAsciiLetter(c))
                return c;
            return char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c);
        }
    }

    [Fact]
    public void HasEquivalentTextAndContentIgnoreBomAndCrLfWhilePreservingBinaryEquality()
    {
        using var folder = new TempAppFolder();
        var textPath = AppPath.Parse("App/wwwroot/custom-css/styles.css");
        folder.WriteBytes(
            "wwwroot/custom-css/styles.css",
            TextContent.From("body {\r\n  color: red;\r\n}\r\n", hasBom: true).Encode()
        );

        Assert.True(folder.App.HasEquivalentText(textPath, "body {\n  color: red;\n}\n"));
        Assert.True(folder.App.HasEquivalentContent(textPath, TextContent.From("body {\n  color: red;\n}\n").Encode()));
        Assert.False(folder.App.HasEquivalentText(textPath, "body {\n  color: blue;\n}\n"));

        var binaryPath = AppPath.Parse("App/wwwroot/logo.bin");
        byte[] binary = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0xFF];
        folder.WriteBytes("wwwroot/logo.bin", binary);

        Assert.True(folder.App.HasEquivalentContent(binaryPath, binary));
        Assert.False(folder.App.HasEquivalentContent(binaryPath, [0x89, 0x50, 0x4E, 0x47, 0x0A, 0xFF]));
    }
}
