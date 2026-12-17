using System;
using System.Linq;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class V8SettingsTests
{
    private static V8AppFileLocation Location(string key) =>
        V8Settings.AppFileLocations.Single(location => location.Setting.Key == key);

    [Theory]
    [InlineData("AppSettings:UiFolder", "ui/")]
    [InlineData("AppSettings:UiFolder", "ui")]
    [InlineData("AppSettings:UiFolder", "/ui\\")]
    [InlineData("AppSettings:AppBasePath", "")]
    [InlineData("AppSettings:AppBasePath", "/")]
    [InlineData("AppSettings:ProcessFileName", "process.bpmn")]
    public void AValueThatNamesWhereV8LookedWithoutTheSettingIsTheDefault(string key, string value)
    {
        Assert.True(Location(key).IsDefault(value));
    }

    [Theory]
    [InlineData("AppSettings:UiFolder", "layouts/")]
    [InlineData("AppSettings:UiFolder", "UI/")]
    [InlineData("AppSettings:UiFolder", "ui/ui/")]
    [InlineData("AppSettings:AppBasePath", "/app/")]
    public void AnotherFolderOrFileIsNot(string key, string value)
    {
        Assert.False(Location(key).IsDefault(value));
    }

    [Fact]
    public void EachLocationIsReadByItsOwnKey()
    {
        Assert.Equal(
            V8Settings.AppFileLocations.Count,
            V8Settings
                .AppFileLocations.Select(location => location.Setting.Key)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count()
        );
    }
}
