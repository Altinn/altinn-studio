using System;
using System.Globalization;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Serialization;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class TextLinesTests
{
    // An error and a problem in the same place have to say the same line and column.
    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("a\nb\n")]
    [InlineData("a\r\nb\r\n")]
    [InlineData("a\rb\r")]
    [InlineData("\n\n\r\r\n\n\r")]
    [InlineData("\r\n")]
    [InlineData("\uFEFF")]
    [InlineData("\uFEFFa: 1\r\nb: 2")]
    [InlineData("\uFEFF\na")]
    [InlineData("a\uFEFFb\n\uFEFFc")]
    public void Position_IsTheLineAndColumnAReadersErrorGives(string source)
    {
        AssertSameAsAReadersError(source);
    }

    // More lines than the first array it rents has room for.
    [Fact]
    public void Position_IsTheLineAndColumnAReadersErrorGives_InATextOfManyLines()
    {
        AssertSameAsAReadersError(_manyLines);
    }

    [Fact]
    public void ReadingATextAgain_AllocatesNothing()
    {
        for (int i = 0; i < 10; i++)
        {
            LastPosition(_manyLines);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        TextPosition last = LastPosition(_manyLines);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(new TextPosition(1501, 1), last);
        Assert.Equal(0, allocated);
    }

    private static readonly string _manyLines = string.Concat(
        Enumerable.Range(0, 500).Select(i => $"a: {i.ToString(CultureInfo.InvariantCulture)}\n\r\nb\r")
    );

    private static TextPosition LastPosition(string source)
    {
        using var lines = new TextLines(source);
        return lines.Position(source.Length);
    }

    private static void AssertSameAsAReadersError(string source)
    {
        using var lines = new TextLines(source);

        // One past the end too, which an index after the text is read as.
        for (int index = 0; index <= source.Length + 1; index++)
        {
            NanoReadError.GetPosition(source, index, out int expectedLine, out int expectedColumn);
            Assert.Equal((index, new TextPosition(expectedLine, expectedColumn)), (index, lines.Position(index)));
        }
    }
}
