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
        TestApp partial = original.WithoutFile("App/Program.cs").WithFile("App/App.csproj", "<Project/>");

        Assert.Contains("App/Program.cs", original.Paths);
        Assert.DoesNotContain("App/Program.cs", partial.Paths);
        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(TestAppSource.Describe(original));
        Assert.Equal("<Project/>", partial.ReadText("App/App.csproj"));
        Assert.Equal(original.ReadText("Dockerfile"), partial.ReadText("Dockerfile"));
    }

    [Fact]
    public void TemplateReplacesOnlyMetadataAndPolicyTokensAndKeepsExactBytes()
    {
        const string policyPath = "App/config/authorization/policy.xml";
        const string metadata = "\uFEFF{ \"id\": \"[ORG]/[APP]\" }\r\n";
        var files = new Dictionary<string, byte[]>
        {
            [TestApp.MetadataPath] = Encoding.UTF8.GetBytes(metadata),
            [policyPath] = "<rule id=\"[ORG]_[APP]\"/>"u8.ToArray(),
            ["App/custom.bin"] = [0xff, .. "[APP]"u8],
        };

        TestApp first = TestApp.FromTemplate(files, "ttd", "first");
        TestApp second = TestApp.FromTemplate(files, "ttd", "second");
        files["App/custom.bin"][0] = 0;
        byte[] copy = first.ReadBytes("App/custom.bin");
        copy[0] = 1;

        Assert.Equal(metadata, Encoding.UTF8.GetString(files[TestApp.MetadataPath]));
        Assert.Equal("\uFEFF{ \"id\": \"ttd/first\" }\r\n", first.ReadText(TestApp.MetadataPath));
        Assert.Equal("<rule id=\"ttd_second\"/>", second.ReadText(policyPath));
        Assert.Equal<byte>([0xff, .. "[APP]"u8], first.ReadBytes("App/custom.bin"));
        Assert.Throws<DecoderFallbackException>(() => second.ReadText("App/custom.bin"));
    }
}
