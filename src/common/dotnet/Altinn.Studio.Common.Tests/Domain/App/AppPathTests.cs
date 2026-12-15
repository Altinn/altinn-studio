using System;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class AppPathTests
{
    [Theory]
    [InlineData("App/App.csproj", "App.csproj", "App", ".csproj", "App")]
    [InlineData("README.md", "README.md", "", ".md", "README")]
    [InlineData("Dockerfile", "Dockerfile", "", "", "Dockerfile")]
    [InlineData("a/b/..c", "..c", "a/b", ".c", ".")]
    [InlineData("a/.env", ".env", "a", "", ".env")]
    [InlineData("a/file.", "file.", "a", "", "file.")]
    [InlineData("App/config/texts/resource.nb.json", "resource.nb.json", "App/config/texts", ".json", "resource.nb")]
    [InlineData("", null, null, null, null)]
    [InlineData("/etc/passwd", null, null, null, null)]
    [InlineData("a/", null, null, null, null)]
    [InlineData("a//b", null, null, null, null)]
    [InlineData("a/../b", null, null, null, null)]
    [InlineData("..", null, null, null, null)]
    [InlineData("./a", null, null, null, null)]
    [InlineData("a\\b", null, null, null, null)]
    [InlineData("a\0b", null, null, null, null)]
    [InlineData("C:/Windows/file.txt", null, null, null, null)]
    [InlineData("C:file.txt", null, null, null, null)]
    [InlineData("a/file.txt:stream", null, null, null, null)]
    public void TryParse_StaysInsideTheApp(
        string value,
        string? fileName,
        string? directory,
        string? extension,
        string? stem
    )
    {
        Assert.Equal(fileName is not null, AppPath.TryParse(value, out AppPath? path));
        Assert.Equal(fileName, path?.FileName);
        Assert.Equal(directory, path?.Directory);
        Assert.Equal(extension, path?.Extension);
        Assert.Equal(stem, path?.FileNameWithoutExtension);
        if (path is not null)
        {
            Assert.Equal(path, AppPath.Parse(value));
            Assert.Equal(path.FileName, path.FileNameWithoutExtension + path.Extension);
            Assert.Equal(string.IsNullOrEmpty(directory) ? null : AppPath.Parse(directory), path.Parent);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => AppPath.Parse(value));
        }

        // The same fixture must work in memory and when a test writes it to a temporary checkout.
        var app = TestApp.Empty();
        if (path is null)
        {
            Assert.ThrowsAny<ArgumentException>(() => app.WithFile(value, "content"));
        }
        else
        {
            Assert.Equal(value, Assert.Single(app.WithFile(value, "content").Paths));
        }
    }

    [Fact]
    public void CombineAndRelativeTo_PreserveCanonicalPosixStructure()
    {
        AppPath ui = AppPath.Parse(AppPaths.Ui);
        AppPath settings = ui.Combine("Task_1").Combine(AppPaths.TaskSettingsFileName);
        Assert.Equal("App/ui/Task_1/Settings.json", settings.Value);
        Assert.Equal(AppPath.Parse("App/ui/Task_1"), settings.Parent);
        Assert.Equal(ui, settings.Parent?.Parent);
        Assert.Equal(AppPath.Parse("App"), ui.Parent);
        Assert.Null(ui.Parent?.Parent);

        Assert.Equal(
            AppPath.Parse("Properties/launchSettings.json"),
            AppPath.Combine(null, AppPaths.LaunchSettingsInProject)
        );
        Assert.Equal(
            AppPath.Parse("App/Properties/launchSettings.json"),
            AppPath.Combine(AppPath.Parse("App"), AppPaths.LaunchSettingsInProject)
        );

        Assert.True(settings.IsUnder(ui));
        Assert.False(ui.IsUnder(ui));
        Assert.False(AppPath.Parse("App/ui-extra/Settings.json").IsUnder(ui));
        Assert.Equal(AppPath.Parse("Task_1/Settings.json"), settings.RelativeTo(ui));
        Assert.Null(AppPath.Parse("App/ui-extra/Settings.json").RelativeTo(ui));

        Assert.True(settings.IsUnder(AppPath.Parse("app/UI"), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            AppPath.Parse("Task_1/Settings.json"),
            settings.RelativeTo(AppPath.Parse("app/UI"), StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public void SingleSegmentAndComparisonHelpers_HandleEdgeCases()
    {
        AppPath ui = AppPath.Parse(AppPaths.Ui);
        Assert.True(AppPath.IsSingleSegment("Task_1"));
        Assert.False(AppPath.IsSingleSegment("Task_1/sub"));
        Assert.False(AppPath.IsSingleSegment(".."));
        Assert.False(AppPath.IsSingleSegment(""));
        Assert.False(AppPath.IsSingleSegment(null));

        Assert.True(ui.TryCombineSegment("Task_1", out AppPath? folder));
        Assert.Equal(AppPath.Parse("App/ui/Task_1"), folder);
        Assert.False(ui.TryCombineSegment("a/b", out _));
        Assert.False(ui.TryCombineSegment("../escape", out _));

        AppPath page = AppPath.Parse("App/ui/Task_1/layouts/Page1.JSON");
        Assert.True(page.HasExtension(".json"));
        Assert.False(page.HasExtension(".xml"));
        Assert.True(page.Equals("app/ui/task_1/layouts/page1.json", StringComparison.OrdinalIgnoreCase));
        Assert.False(page.Equals("app/ui/task_1/layouts/page1.json", StringComparison.Ordinal));
        Assert.True(page.Equals(AppPath.Parse("app/ui/task_1/layouts/page1.json"), StringComparison.OrdinalIgnoreCase));
        Assert.False(page.Equals(AppPath.Parse("app/ui/task_1/layouts/page1.json"), StringComparison.Ordinal));
        Assert.NotEqual(page, AppPath.Parse("app/ui/task_1/layouts/page1.json"));
        Assert.True(AppPath.Parse("App/a.json").CompareTo(AppPath.Parse("App/b.json")) < 0);
    }
}
