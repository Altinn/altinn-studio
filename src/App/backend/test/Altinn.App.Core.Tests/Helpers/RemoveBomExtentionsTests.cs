#nullable disable
using Altinn.App.Core.Helpers;

namespace Altinn.App.Core.Tests.Helpers;

public class RemoveBomExtensionsTests
{
    [Fact]
    public void TestRemoveBom()
    {
        var withBom = new byte[] { 0xEF, 0xBB, 0xBF, 0x23 };

        Assert.Equal(withBom.Length - 3, withBom.RemoveBom().ToArray().Length);
    }

    [Fact]
    public void TestNotRemoveBom()
    {
        var withBom = new byte[] { 0xEF, 0xBB, 0xee, 0xBF, 0x23 };

        Assert.Equal(withBom.Length, withBom.RemoveBom().ToArray().Length);
    }
}
