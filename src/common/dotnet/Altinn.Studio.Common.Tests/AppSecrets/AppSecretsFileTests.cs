using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.Extensions.AspNetCore.Configuration.Secrets;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Altinn.Studio.Common.Tests.AppSecrets;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// The fixtures in src/common/app-contract/testdata/app-secrets give a vault's secrets, an app's secrets setting and the
// file the runtime operator writes for the app, which the operator's tests check it writes. This test reads the file
// with the JSON configuration provider, and the vault with the Key Vault configuration provider, and checks that the
// app gets the same configuration from both. The app's own secrets and the names it lists are our rule, so they are
// secret managers here, as an app would write them, over the provider reading the whole vault for secrets.all.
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
    public void File_GivesWhatTheKeyVaultProviderGives(string name)
    {
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(_fixtures, name)));
        JsonElement root = fixture.RootElement;
        string app = root.GetProperty("app").GetString()!;
        var client = new FakeSecretClient(root.GetProperty("vault"));

        var vault = new ConfigurationBuilder();
        if (root.TryGetProperty("secrets", out JsonElement secrets))
        {
            if (secrets.TryGetProperty("all", out _))
            {
                vault.AddAzureKeyVault(client, new KeyVaultSecretManager());
            }
            else
            {
                string[] names = secrets.GetProperty("names").EnumerateArray().Select(n => n.GetString()!).ToArray();
                vault.AddAzureKeyVault(client, new ListedSecretManager(names));
            }
        }

        vault.AddAzureKeyVault(client, new OwnSecretManager(app + "--"));

        using var file = new MemoryStream(Encoding.UTF8.GetBytes(root.GetProperty("file").GetRawText()));
        IConfiguration fromFile = new ConfigurationBuilder().AddJsonStream(file).Build();

        Assert.Equal(Values(vault.Build()), Values(fromFile));
    }

    private static SortedDictionary<string, string> Values(IConfiguration configuration)
    {
        var values = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string? value) in configuration.AsEnumerable())
        {
            if (value is not null)
            {
                values.Add(key, value);
            }
        }

        return values;
    }

    // The app's own secrets, under the rest of their names.
    private sealed class OwnSecretManager(string prefix) : KeyVaultSecretManager
    {
        public override bool Load(SecretProperties secret) =>
            secret.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        public override string GetKey(KeyVaultSecret secret) =>
            secret.Name[prefix.Length..].Replace("--", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal);
    }

    // The shared secrets the app lists in secrets.names.
    private sealed class ListedSecretManager(string[] names) : KeyVaultSecretManager
    {
        public override bool Load(SecretProperties secret) =>
            names.Contains(secret.Name, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class FakeSecretClient : SecretClient
    {
        private static readonly Uri _vault = new("https://fake.vault.azure.net");
        private readonly List<KeyVaultSecret> _secrets = [];

        public FakeSecretClient(JsonElement vault)
        {
            foreach (JsonElement secret in vault.EnumerateArray())
            {
                string name = secret.GetProperty("name").GetString()!;
                SecretProperties properties = SecretModelFactory.SecretProperties(
                    id: new Uri(_vault, "secrets/" + name),
                    vaultUri: _vault,
                    name: name,
                    managed: secret.TryGetProperty("managed", out JsonElement managed) && managed.GetBoolean(),
                    updatedOn: DateTimeOffset.UnixEpoch
                );
                properties.Enabled = !secret.TryGetProperty("enabled", out JsonElement enabled) || enabled.GetBoolean();
                if (secret.TryGetProperty("expires", out JsonElement expires))
                {
                    properties.ExpiresOn = expires.GetDateTimeOffset();
                }

                if (secret.TryGetProperty("notBefore", out JsonElement notBefore))
                {
                    properties.NotBefore = notBefore.GetDateTimeOffset();
                }

                _secrets.Add(SecretModelFactory.KeyVaultSecret(properties, secret.GetProperty("value").GetString()));
            }
        }

        public override Pageable<SecretProperties> GetPropertiesOfSecrets(
            CancellationToken cancellationToken = default
        ) =>
            Pageable<SecretProperties>.FromPages([
                Page<SecretProperties>.FromValues([.. _secrets.Select(s => s.Properties)], null, new FakeResponse()),
            ]);

        public override Task<Response<KeyVaultSecret>> GetSecretAsync(
            string name,
            string version,
            SecretContentType? outContentType,
            CancellationToken cancellationToken
        )
        {
            KeyVaultSecret secret = _secrets.Single(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)
            );
            return Task.FromResult(Response.FromValue(secret, new FakeResponse()));
        }
    }

    private sealed class FakeResponse : Response
    {
        public override int Status => 200;
        public override string ReasonPhrase => "OK";
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = string.Empty;

        public override void Dispose() { }

        protected override bool ContainsHeader(string name) => false;

        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];

        protected override bool TryGetHeader(string name, out string value)
        {
            value = string.Empty;
            return false;
        }

        protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values)
        {
            values = [];
            return false;
        }
    }
}
