using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class FormsOptionsParserTests
{
    [Fact]
    public void ReadsValuesFromAnOptionList()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(
            """
            [
              // a comment
              { "label": "Yes", "value": "yes" },
              { "label": "No", "Value": "no" },
              { "label": "Number", "value": 1 },
              { "label": "Missing" },
            ]
            """
        );

        Assert.True(FormsOptionsParser.TryParse(bytes, out var options));
        Assert.Equal(["yes", "no", null, null], options.Select(option => option.Value));
    }

    [Fact]
    public void ReadsAnEmptyOptionList()
    {
        Assert.True(FormsOptionsParser.TryParse("[]"u8, out var options));
        Assert.Empty(options);
    }

    [Fact]
    public void HandlesUtf8Bom()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. """[{"value":"a"}]"""u8];

        Assert.True(FormsOptionsParser.TryParse(bytes, out var options));
        Assert.Equal(["a"], options.Select(option => option.Value));
    }

    [Fact]
    public void DuplicateValueKeysYieldNullValue()
    {
        Assert.True(FormsOptionsParser.TryParse("""[{"value":"a","Value":"b"}]"""u8, out var options));
        Assert.Equal([null], options.Select(option => option.Value));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("""[{"value":"a"}, "b"]""")]
    [InlineData("[{")]
    public void RejectsNonOptionListsAndInvalidJson(string json)
    {
        Assert.False(FormsOptionsParser.TryParse(Encoding.UTF8.GetBytes(json), out var options));
        Assert.Empty(options);
    }

    [Fact]
    public void RejectsInvalidUtf8()
    {
        Assert.False(FormsOptionsParser.TryParse([0xFF, 0xFE], out var options));
        Assert.Empty(options);
    }
}
