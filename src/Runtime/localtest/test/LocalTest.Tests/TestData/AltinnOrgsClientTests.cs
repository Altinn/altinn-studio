using Xunit;

namespace LocalTest.Tests.TestData;

public class AltinnOrgsClientTests
{
    [Theory]
    [InlineData("skd", "974761076")]
    [InlineData("digdir", "991825827")]
    public async Task GetOrgNumberForToken_ServiceOwnerInTheCdn_GetsItsOwnNumber(string org, string expected)
    {
        Assert.Equal(expected, await FakeAltinnOrgs.Client().GetOrgNumberForToken(org));
    }

    [Theory]
    [InlineData("ttd")]
    [InlineData("TTD")]
    public async Task GetOrgNumberForToken_Ttd_GetsDigdirsNumberWithoutTheCdn(string org)
    {
        // A client that fails as when offline, so the number cannot come from the CDN
        Assert.Equal("991825827", await FakeAltinnOrgs.Client(json: null).GetOrgNumberForToken(org));
    }

    [Fact]
    public async Task GetOrgNumberForToken_OrgNotInTheCdn_GetsDigdirsNumber()
    {
        Assert.Equal("991825827", await FakeAltinnOrgs.Client().GetOrgNumberForToken("myorg"));
    }

    [Fact]
    public async Task GetOrgNumberForToken_CdnUnreachable_GetsDigdirsNumber()
    {
        Assert.Equal("991825827", await FakeAltinnOrgs.Client(json: null).GetOrgNumberForToken("skd"));
    }
}
