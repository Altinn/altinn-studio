using System;
using System.Collections.Generic;
using System.Text;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class TestAppTests
{
    [Fact]
    public void EachVariantRetainsItsOwnFiles()
    {
        TestApp original = TestApp.MinimalV8();
        TestApp partial = original.WithoutFile(AppPaths.Program).WithFile(AppPaths.Project, "<Project/>");

        Assert.Contains(AppPaths.Program, original.Paths);
        Assert.DoesNotContain(AppPaths.Program, partial.Paths);
        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(TestAppSource.Describe(original));
        Assert.Equal("<Project/>", partial.ReadText(AppPaths.Project));
        Assert.Equal(original.ReadText(AppPaths.Dockerfile), partial.ReadText(AppPaths.Dockerfile));
    }

    [Fact]
    public void TemplateReplacesOnlyMetadataAndPolicyTokensAndKeepsExactBytes()
    {
        const string metadata = "\uFEFF{ \"id\": \"[ORG]/[APP]\" }\r\n";
        var files = new Dictionary<string, byte[]>
        {
            [AppPaths.Metadata] = Encoding.UTF8.GetBytes(metadata),
            [AppPaths.Policy] = "<rule id=\"[ORG]_[APP]\"/>"u8.ToArray(),
            ["App/custom.bin"] = [0xff, .. "[APP]"u8],
        };

        TestApp first = TestApp.FromTemplate(files, "ttd", "first");
        TestApp second = TestApp.FromTemplate(files, "ttd", "second");
        files["App/custom.bin"][0] = 0;
        byte[] copy = first.ReadBytes("App/custom.bin");
        copy[0] = 1;

        Assert.Equal(metadata, Encoding.UTF8.GetString(files[AppPaths.Metadata]));
        Assert.Equal("\uFEFF{ \"id\": \"ttd/first\" }\r\n", first.ReadText(AppPaths.Metadata));
        Assert.Equal("<rule id=\"ttd_second\"/>", second.ReadText(AppPaths.Policy));
        Assert.Equal<byte>([0xff, .. "[APP]"u8], first.ReadBytes("App/custom.bin"));
        Assert.Throws<DecoderFallbackException>(() => second.ReadText("App/custom.bin"));
    }
}
