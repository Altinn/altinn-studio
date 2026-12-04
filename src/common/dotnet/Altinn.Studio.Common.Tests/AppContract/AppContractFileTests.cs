using System.IO;
using Altinn.Studio.Common.AppContract;
using Altinn.Studio.Common.Domain;
using Xunit;

namespace Altinn.Studio.Common.Tests.AppContract;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class AppContractFileTests
{
    [Fact]
    public void Embedded_GivesRuntimeVersion9ToEveryAltinnApp9Release()
    {
        var nine = Assert.Single(AppContractFile.Embedded.RuntimeVersions);

        Assert.Equal(9, nine.Version.Number);
        Assert.True(nine.IsImplementedBy(Version("9.0.0-preview.1")));
        Assert.True(nine.IsImplementedBy(Version("9.4.2")));
        Assert.False(nine.IsImplementedBy(Version("8.11.0")));
        Assert.False(nine.IsImplementedBy(Version("10.0.0-preview.1")));
    }

    [Fact]
    public void Parse_RefusesARuntimeVersionBefore9()
    {
        const string json = """
            {"runtimeVersions": [{"version": 8, "altinnAppVersions": {"from": "8.0.0", "before": "9.0.0"}}]}
            """;

        Assert.Throws<InvalidDataException>(() => AppContractFile.Parse(json));
    }

    private static SemanticVersion Version(string value) =>
        SemanticVersion.TryParse(value, out SemanticVersion? version) ? version : throw new InvalidDataException(value);
}
