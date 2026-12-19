#nullable disable
using Altinn.App.Core.Models;

#pragma warning disable CA1806 // Do not ignore method results

namespace Altinn.App.PlatformServices.Tests.Models;

public class AppIdentifierTests
{
    [Fact]
    public void Constructor_AppId_ShouldReturnValidInstance()
    {
        var org = "ttd";
        var app = "test-app";
        var appId = $"{org}/{app}";

        var appIdentifier = new AppIdentifier(appId);

        Assert.Equal(org, appIdentifier.Org);
        Assert.Equal(app, appIdentifier.App);
        Assert.Equal(appId, appIdentifier.ToString());
    }

    [Theory]
    [InlineData("ttd//test-app")]
    [InlineData("ttd\\test-app")]
    [InlineData("test-app")]
    public void Constructor_AppId_ShouldThrowException(string appId)
    {
        Action action = () => new AppIdentifier(appId);

        Assert.ThrowsAny<ArgumentException>(action);
    }

    [Fact]
    public void Constructor_OrgApp_ShouldReturnValidInstance()
    {
        var org = "ttd";
        var app = "test-app";
        var appId = $"{org}/{app}";

        var appIdentifier = new AppIdentifier(org, app);

        Assert.Equal(org, appIdentifier.Org);
        Assert.Equal(app, appIdentifier.App);
        Assert.Equal(appId, appIdentifier.ToString());
    }

    [Theory]
    [InlineData("ttd", null)]
    [InlineData(null, "test-app")]
    public void Constructor_Null_ShouldThrowException(string org, string app)
    {
        Action action = () => new AppIdentifier(org, app);

        Assert.ThrowsAny<ArgumentNullException>(action);
    }

    [Fact]
    public void Constructor_NullAppId_ShouldThrowException()
    {
        Action action = () => new AppIdentifier((string)null);

        Assert.ThrowsAny<ArgumentNullException>(action);
    }

    [Fact]
    public void Constructor_Equals_ShouldBeEqual()
    {
        var org = "ttd";
        var app = "test-app";

        var appIdentifier1 = new AppIdentifier(org, app);
        var appIdentifier2 = new AppIdentifier(org, app);

        Assert.Equivalent(appIdentifier2, appIdentifier1, strict: true);
        Assert.Equal(appIdentifier2.GetHashCode(), appIdentifier1.GetHashCode());
    }

    [Theory]
    [InlineData(
        "https://dihe.apps.tt02.altinn.no/dihe/redusert-foreldrebetaling-bhg/api/v1/lookup/person",
        "dihe",
        "redusert-foreldrebetaling-bhg"
    )]
    public void CreateFromUrl_ValidUrl_ShouldConstruct(string url, string expectedOrg, string expectedApp)
    {
        AppIdentifier appIdentifier = AppIdentifier.CreateFromUrl(url);

        Assert.Equal(expectedOrg, appIdentifier.Org);
        Assert.Equal(expectedApp, appIdentifier.App);
    }

    [Theory]
    [InlineData("https://dihe.apps.tt02.altinn.no/dihe")]
    [InlineData("dihe/redusert-foreldrebetaling-bhg")]
    public void CreateFromUrl_InvalidUrl_ShouldThrowArgumentException(string url)
    {
        Action action = () => AppIdentifier.CreateFromUrl(url);

        Assert.ThrowsAny<ArgumentException>(action);
    }

    [Fact]
    public void CreateFromUrl_Null_ShouldThrowArgumentNullException()
    {
        Action action = () => AppIdentifier.CreateFromUrl(null);

        Assert.ThrowsAny<ArgumentNullException>(action);
    }
}

#pragma warning restore CA1806 // Do not ignore method results
