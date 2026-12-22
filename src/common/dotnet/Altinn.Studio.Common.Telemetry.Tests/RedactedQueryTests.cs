using System;
using Xunit;

namespace Altinn.Studio.Common.Telemetry.Tests;

public sealed class RedactedQueryTests
{
    [Theory]
    [InlineData("token=secret", "token=Redacted")]
    [InlineData("token=secret&flag&sig=signature&empty=", "token=Redacted&flag&sig=Redacted&empty=Redacted")]
    [InlineData("a=b=c", "a=Redacted")]
    [InlineData("=value", "=Redacted")]
    [InlineData("a=1&&b=2", "a=Redacted&&b=Redacted")]
    [InlineData("a=1&", "a=Redacted&")]
    [InlineData("&a=1", "&a=Redacted")]
    [InlineData("flag", "flag")]
    [InlineData("&", "&")]
    [InlineData("q=Redacted&flag", "q=Redacted&flag")]
    public void Redacts_EveryValue_AndKeepsTheNames(string query, string expected)
    {
        Assert.Equal(expected, RequestTelemetry.RedactedQuery(query));
    }

    [Theory]
    [InlineData("flag")]
    [InlineData("q=Redacted&flag&sig=Redacted")]
    public void Returns_TheQueryItself_WhenNoValueNeedsRedacting(string query)
    {
        Assert.Same(query, RequestTelemetry.RedactedQuery(query));
    }

    [Fact]
    public void Allocates_OnlyTheResult()
    {
        const string query = "token=secret&flag&sig=signature&empty=&page=2&filter=name%20eq%20x";
        RequestTelemetry.RedactedQuery(query);

        long before = GC.GetAllocatedBytesForCurrentThread();
        string redacted = RequestTelemetry.RedactedQuery(query);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // A string's object header, length and terminator, then its characters.
        Assert.InRange(allocated, 1, 32 + (redacted.Length * sizeof(char)));
    }
}
