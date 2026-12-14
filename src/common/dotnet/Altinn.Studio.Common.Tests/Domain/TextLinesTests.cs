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
    [InlineData("﻿")]
    [InlineData("﻿a: 1\r\nb: 2")]
    [InlineData("﻿\na")]
    [InlineData("a﻿b\n﻿c")]
    public void Position_IsTheLineAndColumnAReadersErrorGives(string source)
    {
        var lines = new TextLines(source);

        // One past the end too, which an index after the text is read as.
        for (int index = 0; index <= source.Length + 1; index++)
        {
            NanoReadError.GetPosition(source, index, out int expectedLine, out int expectedColumn);
            Assert.Equal((index, new TextPosition(expectedLine, expectedColumn)), (index, lines.Position(index)));
        }
    }
}
