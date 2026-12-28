using System.Text;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class TestAppTests
{
    [Fact]
    public void EachVariantRetainsItsOwnFilesAndExactBytes()
    {
        byte[] raw = [0xff, 0x01];
        TestApp original = TestApp.MinimalV8().WithFile("App/custom.bin", raw);
        raw[0] = 0;
        TestApp partial = original.WithoutFile(AppPaths.Program).WithFile(AppPaths.Project, "<Project/>");
        byte[] copy = original.ReadBytes("App/custom.bin");
        copy[0] = 1;

        Assert.Contains(AppPaths.Program, original.Paths);
        Assert.DoesNotContain(AppPaths.Program, partial.Paths);
        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(TestAppSource.Describe(original));
        Assert.Equal("<Project/>", partial.ReadText(AppPaths.Project));
        Assert.Equal(original.ReadText(AppPaths.Dockerfile), partial.ReadText(AppPaths.Dockerfile));
        Assert.Equal<byte>([0xff, 0x01], original.ReadBytes("App/custom.bin"));
        Assert.Throws<DecoderFallbackException>(() => original.ReadText("App/custom.bin"));
    }
}
