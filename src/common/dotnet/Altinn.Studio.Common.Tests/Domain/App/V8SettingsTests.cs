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

    [Fact]
    public void TheRuntimeSettingsAreTheKeysThatV9GetsFromTheRuntime()
    {
        RuntimeVersionSetup nine = TestContract.Value.RuntimeVersions.Single(version => version.Version.Number == 9);
        // An environment variable names a configuration key with __ where the key has :.
        var startupKeys = nine
            .StartupValues.Where(value => value.Name.Contains("__", StringComparison.Ordinal))
            .Select(value => value.Name.Replace("__", ":", StringComparison.Ordinal));

        Assert.Contains("Kestrel:EndPoints:Http:Url", startupKeys);
        Assert.Equal(
            nine.RuntimeConfiguration.Concat(nine.FormsApp.RuntimeConfiguration)
                .Select(key => key.Name)
                .Concat(startupKeys)
                .OrderBy(key => key, StringComparer.Ordinal),
            V8Settings
                .RuntimeSettings.Select(setting => setting.Setting.Key)
                .OrderBy(key => key, StringComparer.Ordinal)
        );
    }

    [Theory]
    [InlineData("GeneralSettings:HostName", "local.altinn.cloud", true)]
    [InlineData("GeneralSettings:HostName", "altinn3local.no", false)]
    [InlineData("GeneralSettings:HostName", "LOCAL.altinn.cloud", false)]
    [InlineData("EFormidlingClientSettings:BaseUrl", "http://localhost:9093/api/", false)]
    public void OnlyWhatV8GaveTheAppIsTheV8Value(string key, string value, bool isV8Value)
    {
        Assert.Equal(
            isV8Value,
            V8Settings.RuntimeSettings.Single(setting => setting.Setting.Key == key).IsV8Value(value)
        );
    }
}
