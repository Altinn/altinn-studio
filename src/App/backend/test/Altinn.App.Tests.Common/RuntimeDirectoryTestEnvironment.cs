using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.App.Core.Internal.ProvisionedSecrets;

namespace Altinn.App.Tests.Common;

/// <summary>
/// <para>The runtime's side of the runtime directory, for a test host that has to start. Runtime version 9's setup
/// gives a deployed app a runtime directory with its runtime configuration, its secrets and the secrets we provision
/// for it, and the app libraries refuse to start without one.</para>
/// <para>This writes a runtime directory into a temporary directory, with throwaway versions of both provisioned
/// secrets, and hands back the startup value that points an app at it.</para>
/// </summary>
public static class RuntimeDirectoryTestEnvironment
{
    /// <summary>
    /// A <c>WorkflowEngineCallback</c> code, so that the enqueue path can mint callback tokens and the
    /// always-on startup validation of that code passes for every test host.
    /// </summary>
    private const string AppCodesJson = """
        {
          "AppCodes": {
            "WorkflowEngineCallback": [
              {
                "Id": "test",
                "Code": "test-workflow-engine-callback-secret-long-enough",
                "IssuedAt": "2020-01-01T00:00:00Z",
                "ExpiresAt": "2999-01-01T00:00:00Z"
              }
            ]
          }
        }
        """;

    /// <summary>The file of runtime configuration that is the same in every environment.</summary>
    public const string CommonRuntimeConfigurationFile = "10-common.json";

    private static readonly Lazy<string> _provisionedDirectory = new(
        CreateProvisionedDirectory,
        LazyThreadSafetyMode.ExecutionAndPublication
    );

    private static readonly Lazy<string> _emptyDirectory = new(
        () => Create(Directory.CreateTempSubdirectory("altinn-app-runtime-empty-").FullName),
        LazyThreadSafetyMode.ExecutionAndPublication
    );

    /// <summary>
    /// A runtime directory with a usable Maskinporten client and a usable app code, created once per test process.
    /// </summary>
    public static string RuntimeDirectory => _provisionedDirectory.Value;

    /// <summary>
    /// The startup value a deployed app receives, pointing at <see cref="RuntimeDirectory"/>. Use it where the
    /// host has to start.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Variables => VariablesFor(RuntimeDirectory);

    /// <summary>
    /// The same startup value, pointing at a runtime directory with nothing provisioned. Use it where a
    /// container is built but never started, and the test supplies the settings it wants some other way. A test that
    /// does start its host needs <see cref="Variables"/> instead.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> VariablesWithNothingProvisioned =>
        VariablesFor(_emptyDirectory.Value);

    /// <summary>
    /// The startup value a deployed app receives, pointing at <paramref name="runtimeDirectory"/>, which gets the
    /// subdirectories the libraries require.
    /// </summary>
    /// <param name="runtimeDirectory">The directory standing in for the runtime directory.</param>
    public static IReadOnlyList<KeyValuePair<string, string?>> VariablesFor(string runtimeDirectory) =>
        [
            new(Core.Internal.Runtime.RuntimeDirectory.VariableName, Create(runtimeDirectory)),
            new(Core.Internal.Runtime.RuntimeRequirements.EnvironmentVariable, Environment),
        ];

    /// <summary>
    /// The environment a test host runs in. Test hosts stand in for a deployed app in an environment that supplies
    /// every feature, since the test apps use them all with fakes for the services.
    /// </summary>
    public const string Environment = "tt02";

    /// <summary>
    /// Creates the runtime directory's subdirectories in <paramref name="runtimeDirectory"/>, with
    /// <see cref="TestRuntimeConfiguration"/> as the common runtime configuration unless the directory has it.
    /// </summary>
    /// <param name="runtimeDirectory">The directory standing in for the runtime directory.</param>
    /// <returns><paramref name="runtimeDirectory"/>.</returns>
    public static string Create(string runtimeDirectory)
    {
        var directory = new Core.Internal.Runtime.RuntimeDirectory(runtimeDirectory);
        Directory.CreateDirectory(directory.RuntimeConfiguration);
        Directory.CreateDirectory(directory.AppSecrets);
        Directory.CreateDirectory(directory.ProvisionedSecrets);
        string common = Path.Join(directory.RuntimeConfiguration, CommonRuntimeConfigurationFile);
        if (!File.Exists(common))
        {
            File.WriteAllText(common, TestRuntimeConfiguration.Json());
        }

        return runtimeDirectory;
    }

    /// <summary>
    /// Writes <paramref name="values"/> as the environment's runtime configuration of <paramref name="runtimeDirectory"/>,
    /// which overrides <see cref="TestRuntimeConfiguration"/>. A test that sets a key of runtime configuration has to
    /// set it here, since runtime configuration overrides every other source.
    /// </summary>
    /// <param name="runtimeDirectory">The directory standing in for the runtime directory.</param>
    /// <param name="values">The keys, such as <c>GeneralSettings:HostName</c>, and their values.</param>
    public static void WriteEnvironmentConfiguration(
        string runtimeDirectory,
        IEnumerable<KeyValuePair<string, string?>> values
    ) =>
        File.WriteAllText(
            Path.Join(
                new Core.Internal.Runtime.RuntimeDirectory(Create(runtimeDirectory)).RuntimeConfiguration,
                "20-environment.json"
            ),
            TestRuntimeConfiguration.Json(values)
        );

    /// <summary>
    /// The provisioned secrets of <paramref name="runtimeDirectory"/>.
    /// </summary>
    /// <param name="runtimeDirectory">The directory standing in for the runtime directory.</param>
    public static string ProvisionedSecretsOf(string runtimeDirectory) =>
        new Core.Internal.Runtime.RuntimeDirectory(Create(runtimeDirectory)).ProvisionedSecrets;

    /// <summary>
    /// Writes a usable Maskinporten client into the provisioned secrets of <paramref name="runtimeDirectory"/>.
    /// </summary>
    /// <param name="runtimeDirectory">The directory standing in for the runtime directory.</param>
    /// <param name="clientId">The client id the app should read.</param>
    public static void WriteMaskinportenClient(string runtimeDirectory, string clientId = "test-client") =>
        File.WriteAllText(
            Path.Join(ProvisionedSecretsOf(runtimeDirectory), ProvisionedSecretFiles.Maskinporten.FileName),
            CreateMaskinportenSettingsJson(clientId)
        );

    /// <summary>
    /// Writes a usable set of app codes into the provisioned secrets of <paramref name="runtimeDirectory"/>.
    /// </summary>
    /// <param name="runtimeDirectory">The directory standing in for the runtime directory.</param>
    public static void WriteAppCodes(string runtimeDirectory) =>
        File.WriteAllText(
            Path.Join(ProvisionedSecretsOf(runtimeDirectory), ProvisionedSecretFiles.AppCodes.FileName),
            AppCodesJson
        );

    /// <summary>
    /// The contents of the Maskinporten file, in the shape the operator writes: the credentials wrapped in a
    /// <c>MaskinportenSettings</c> object, with a complete RSA private key as a JWK.
    /// </summary>
    /// <param name="clientId">The client id the app should read.</param>
    /// <param name="authority">The Maskinporten authority the app should read.</param>
    public static string CreateMaskinportenSettingsJson(
        string clientId = "test-client",
        string authority = "https://test.maskinporten.no/"
    )
    {
        var settings = new JsonObject
        {
            ["MaskinportenSettings"] = new JsonObject
            {
                ["Authority"] = authority,
                ["ClientId"] = clientId,
                ["Jwk"] = CreateJwk(),
            },
        };

        return settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// A freshly generated RSA private key as a JWK. Every component the app libraries require is present:
    /// an incomplete key is rejected the moment a token is minted, which is too late for a test host.
    /// </summary>
    private static JsonObject CreateJwk()
    {
        using RSA rsa = RSA.Create(2048);
        RSAParameters parameters = rsa.ExportParameters(includePrivateParameters: true);

        return new JsonObject
        {
            ["kty"] = "RSA",
            ["use"] = "sig",
            ["kid"] = Guid.NewGuid().ToString("N"),
            ["alg"] = "RS256",
            ["n"] = Encode(parameters.Modulus),
            ["e"] = Encode(parameters.Exponent),
            ["d"] = Encode(parameters.D),
            ["p"] = Encode(parameters.P),
            ["q"] = Encode(parameters.Q),
            ["dp"] = Encode(parameters.DP),
            ["dq"] = Encode(parameters.DQ),
            ["qi"] = Encode(parameters.InverseQ),
        };
    }

    private static string Encode(byte[]? component) =>
        component is null ? string.Empty : Base64Url.EncodeToString(component);

    private static string CreateProvisionedDirectory()
    {
        string runtimeDirectory = Create(Directory.CreateTempSubdirectory("altinn-app-runtime-").FullName);
        WriteMaskinportenClient(runtimeDirectory);
        WriteAppCodes(runtimeDirectory);

        return runtimeDirectory;
    }
}
