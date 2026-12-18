using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Altinn.Studio.Common.Domain.App;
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

    // A secret the app reads under its own name, listed or with every secret, is in the configuration under the key
    // AppSecretNames gives, which the upgrade writes into the app's code. A secret with more than a name and a value
    // can be left out, and the app's own secret takes the key from a shared one with the same key.
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void SecretReadUnderItsName_IsAtItsConfigurationKey(string name)
    {
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(_fixtures, name)));
        JsonElement root = fixture.RootElement;
        string prefix = root.GetProperty("app").GetString() + "--";
        bool hasSecrets = root.TryGetProperty("secrets", out JsonElement secrets);
        bool all = hasSecrets && secrets.TryGetProperty("all", out JsonElement allValue) && allValue.GetBoolean();
        string[] listed =
            hasSecrets && secrets.TryGetProperty("names", out JsonElement names)
                ? [.. names.EnumerateArray().Select(listedName => listedName.GetString()!)]
                : [];
        JsonElement[] vault = [.. root.GetProperty("vault").EnumerateArray()];
        string[] ownKeys =
        [
            .. vault
                .Select(secret => secret.GetProperty("name").GetString()!)
                .Where(secretName => secretName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(secretName => AppSecretNames.ConfigurationKey(secretName[prefix.Length..])!),
        ];
        var configuration = root.GetProperty("configuration")
            .EnumerateObject()
            .ToDictionary(
                property => property.Name,
                property => property.Value.GetString(),
                StringComparer.OrdinalIgnoreCase
            );

        foreach (JsonElement secret in vault.Where(secret => secret.EnumerateObject().Count() == 2))
        {
            string secretName = secret.GetProperty("name").GetString()!;
            string? key = AppSecretNames.ConfigurationKey(secretName);
            if (
                key is null
                || !(all || listed.Contains(secretName, StringComparer.OrdinalIgnoreCase))
                || (
                    !secretName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && ownKeys.Contains(key, StringComparer.OrdinalIgnoreCase)
                )
            )
            {
                continue;
            }

            Assert.Equal(secret.GetProperty("value").GetString(), configuration[key]);
        }
    }

    [Theory]
    [InlineData("Shared-ApiKey", "Shared-ApiKey")]
    [InlineData("Section--Key", "Section:Key")]
    [InlineData("app--Section--Key", "app:Section:Key")]
    [InlineData("Section_Key", null)]
    [InlineData("", null)]
    public void ConfigurationKey_IsTheNameWithAColonForEachDoubleHyphen(string name, string? key) =>
        Assert.Equal(key, AppSecretNames.ConfigurationKey(name));
}
