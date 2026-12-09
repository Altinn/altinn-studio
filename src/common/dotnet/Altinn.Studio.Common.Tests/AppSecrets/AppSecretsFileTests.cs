using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Altinn.Studio.Common.Tests.AppSecrets;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// The fixtures in src/common/app-contract/testdata/app-secrets give a vault's secrets, an app's secrets setting, the file
// the runtime operator writes for the app, and the configuration the app reads from it. The operator's tests check that
// it writes the file. This test checks that .NET's JSON configuration provider reads the file as that configuration.
public sealed class AppSecretsFileTests
{
    private static readonly string _fixtures = Path.Combine(AppContext.BaseDirectory, "AppContract", "app-secrets");

    public static TheoryData<string> Fixtures()
    {
        var names = new TheoryData<string>();
        foreach (string path in Directory.GetFiles(_fixtures, "*.json").Order(StringComparer.Ordinal))
        {
            names.Add(Path.GetFileName(path));
        }

        return names;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void File_GivesTheConfiguration(string name)
    {
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(_fixtures, name)));
        JsonElement root = fixture.RootElement;

        using var file = new MemoryStream(Encoding.UTF8.GetBytes(root.GetProperty("file").GetRawText()));
        IConfiguration fromFile = new ConfigurationBuilder().AddJsonStream(file).Build();
        var read = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string? value) in fromFile.AsEnumerable())
        {
            if (value is not null)
            {
                read.Add(key, value);
            }
        }

        var expected = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in root.GetProperty("configuration").EnumerateObject())
        {
            expected.Add(property.Name, property.Value.GetString()!);
        }

        Assert.Equal(expected, read);
    }
}
