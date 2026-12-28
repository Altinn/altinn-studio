using System;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

internal static class JsonDocumentTest
{
    internal delegate bool Parser<T>(ReadOnlySpan<byte> bytes, out T? document, out AppFileError? error)
        where T : class;

    internal static T Read<T>(string text, Parser<T> parse)
        where T : class
    {
        Assert.True(parse(Encoding.UTF8.GetBytes(text), out var document, out var error));
        Assert.Null(error);
        return Assert.IsType<T>(document);
    }
}
