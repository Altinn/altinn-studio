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
    [InlineData("App/App.csproj", "App.csproj", "App")]
    [InlineData("README.md", "README.md", "")]
    [InlineData("Dockerfile", "Dockerfile", "")]
    [InlineData("a/b/..c", "..c", "a/b")]
    [InlineData("a/.env", ".env", "a")]
    [InlineData("App/config/texts/resource.nb.json", "resource.nb.json", "App/config/texts")]
    [InlineData("", null, null)]
    [InlineData("/etc/passwd", null, null)]
    [InlineData("a/", null, null)]
    [InlineData("a//b", null, null)]
    [InlineData("a/../b", null, null)]
    [InlineData("..", null, null)]
    [InlineData("./a", null, null)]
    [InlineData("a\\b", null, null)]
    [InlineData("a\0b", null, null)]
    [InlineData("C:/Windows/file.txt", null, null)]
    [InlineData("C:file.txt", null, null)]
    [InlineData("a/file.txt:stream", null, null)]
    public void TryParse_StaysInsideTheApp(string value, string? fileName, string? directory)
    {
        Assert.Equal(fileName is not null, AppPath.TryParse(value, out AppPath? path));
        Assert.Equal(fileName, path?.FileName);
        Assert.Equal(directory, path?.Directory);
        if (path is not null)
        {
            Assert.Equal(path, AppPath.Parse(value));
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
    public void CombineAndComparisons_PreserveCanonicalPosixStructure()
    {
        AppPath ui = AppPath.Parse(AppPaths.Ui);
        AppPath settings = ui.Combine("Task_1").Combine(AppPaths.TaskSettingsFileName);
        Assert.Equal("App/ui/Task_1/Settings.json", settings.Value);
        Assert.Equal(AppPath.Parse("App/ui/Task_1"), settings.Parent);
        Assert.Equal(ui, settings.Parent?.Parent);
        Assert.Equal(AppPath.Parse("App"), ui.Parent);
        Assert.Null(ui.Parent?.Parent);

        Assert.True(ui.TryCombine("Task_1/Settings.json", out AppPath? combined));
        Assert.Equal(settings, combined);
        Assert.False(ui.TryCombine("../escape", out _));
        Assert.False(ui.TryCombine(null, out _));
        Assert.Throws<ArgumentException>(() => ui.Combine("../escape"));

        AppPath page = AppPath.Parse("App/ui/Task_1/layouts/Page1.JSON");
        Assert.True(page.Equals("app/ui/task_1/layouts/page1.json", StringComparison.OrdinalIgnoreCase));
        Assert.False(page.Equals("app/ui/task_1/layouts/page1.json", StringComparison.Ordinal));
        Assert.True(page.Equals(AppPath.Parse("app/ui/task_1/layouts/page1.json"), StringComparison.OrdinalIgnoreCase));
        Assert.False(page.Equals(AppPath.Parse("app/ui/task_1/layouts/page1.json"), StringComparison.Ordinal));
        Assert.NotEqual(page, AppPath.Parse("app/ui/task_1/layouts/page1.json"));

        AppPath a = AppPath.Parse("App/a.json");
        AppPath b = AppPath.Parse("App/b.json");
        Assert.True(a < b);
        Assert.True(a <= b);
        Assert.True(b > a);
        Assert.True(b >= a);
    }
}
