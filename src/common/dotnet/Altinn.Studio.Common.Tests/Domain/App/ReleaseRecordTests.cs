using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// Each valid case in src/common/app-contract/testdata/release-record has an app's files and the labels its record has.
// Its name starts with the kind of release. The Go tests read the same labels.
public sealed class ReleaseRecordTests
{
    private static readonly string _cases = Path.Combine(
        AppContext.BaseDirectory,
        "AppContract",
        "release-record",
        "valid"
    );

    public static TheoryData<string> Cases() =>
        [.. Directory.GetDirectories(_cases).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Record_HasTheLabelsInTheFixture(string name)
    {
        string folder = Path.Combine(_cases, name, "files");
        var reader = new AppDescriptionReader();
        foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            AppPath path = AppPath.Parse(Path.GetRelativePath(folder, file).Replace('\\', '/'));
            if (reader.Needs(path))
            {
                reader.Read(path, File.ReadAllBytes(file));
            }
        }
        var expected = JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(_cases, name, "labels.json"))
        )!;

        AcceptedRelease release = Assert
            .IsType<ReleaseDecision.Accepted>(reader.Build().AcceptRelease(TestContract.Value, TestContract.Owner))
            .Release;

        Assert.Equal(
            name.StartsWith("without-runtime-version-", StringComparison.Ordinal)
                ? typeof(AcceptedRelease.WithoutRuntimeVersion)
                : typeof(AcceptedRelease.OnRuntimeVersion),
            release.GetType()
        );
        Assert.Equal(expected.OrderBy(l => l.Key, StringComparer.Ordinal), release.Record());
    }
}
