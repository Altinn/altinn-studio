using Altinn.Studio.Common.Domain;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class ServiceOwnerCodeTests
{
    public static TheoryData<string, bool> Codes() => SharedCases.Read("service-owner-codes.json");

    [Theory]
    [MemberData(nameof(Codes))]
    public void TryParse_FollowsTheSharedCases(string value, bool valid)
    {
        Assert.Equal(valid, ServiceOwnerCode.TryParse(value, out ServiceOwnerCode code));
        Assert.Equal(valid ? value : string.Empty, code.ToString());
    }

    [Fact]
    public void TryParse_RefusesNull()
    {
        Assert.False(ServiceOwnerCode.TryParse(null, out _));
    }

    [Fact]
    public void Parse_ThrowsOnAnInvalidCode()
    {
        Assert.Equal("ttd", ServiceOwnerCode.Parse("ttd").ToString());
        Assert.Throws<System.ArgumentException>(() => ServiceOwnerCode.Parse("TTD"));
    }

    [Fact]
    public void Value_ThrowsForTheDefaultValue()
    {
        Assert.Throws<System.InvalidOperationException>(() => default(ServiceOwnerCode).Value);
        Assert.Equal(default(ServiceOwnerCode), default(ServiceOwnerCode));
        Assert.NotEqual(default, ServiceOwnerCode.Parse("ttd"));
    }
}
