using System;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class AppPathsTests
{
    [Theory]
    [InlineData(AppPaths.Project, "App.csproj")]
    [InlineData(AppPaths.Metadata, "config/applicationmetadata.json")]
    public void ProjectRelativeRebasesPathsInsideTheAppFolder(string convention, string expected)
    {
        Assert.Equal(expected, AppPaths.ProjectRelative(convention));
    }

    [Theory]
    [InlineData(AppPaths.Spec)]
    [InlineData(AppPaths.Dockerfile)]
    [InlineData("App/")]
    [InlineData("App/../other")]
    [InlineData("App.Tests/App.Tests.csproj")]
    [InlineData("App/config\\file")]
    public void OnlyPathsInsideTheProjectCanBeRebased(string path) =>
        Assert.Throws<ArgumentException>(() => AppPaths.ProjectRelative(path));

    [Fact]
    public void DiscoveryKeepsTheFolderNameAndHonorsTheSourcesCasing()
    {
        const string folder = "Tilsyn_Øst";
        string path = AppPaths.TaskSettings(folder);
        Assert.Equal("App/ui/Tilsyn_Øst/Settings.json", path);
        Assert.Equal(folder, AppPaths.TaskFolder(path, "App/ui/", StringComparison.Ordinal));
        Assert.Null(AppPaths.TaskFolder(path, "App/UI/", StringComparison.Ordinal));
        Assert.Equal(folder, AppPaths.TaskFolder(path, "App/UI/", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(AppPaths.UiSettings)]
    [InlineData("App/ui/Task_1/layouts/Settings.json")]
    [InlineData("App/ui//Settings.json")]
    [InlineData("App/ui/Task_1/otherSettings.json")]
    [InlineData("App/ui/Task_1/Settings.json.bak")]
    [InlineData("Other/App/ui/Task_1/Settings.json")]
    public void OnlySettingsInDirectChildrenIdentifyFolders(string path) =>
        Assert.Null(AppPaths.TaskFolder(path, "App/ui/", StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("nested/task")]
    [InlineData("nested\\task")]
    [InlineData("C:drive")]
    [InlineData("a\0b")]
    public void SettingsRequireASingleFolderName(string folder) =>
        Assert.Throws<ArgumentException>(() => AppPaths.TaskSettings(folder));
}
