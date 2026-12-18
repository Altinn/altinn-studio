using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class SecretsClientCallsTests
{
    private const string Id = "csharp.secretsClient";
    private const string Rewrite = "csharp.rewrite.secretsFromConfiguration";
    private const string Manual = "csharp.rewrite.secretsClientCall";

    // The usings a project of an app has without writing them.
    private const string GlobalUsings = """
        global using System;
        global using System.Threading.Tasks;
        global using Microsoft.Extensions.Configuration;
        global using Microsoft.Extensions.DependencyInjection;
        """;

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Internal.Secrets
                {
                    public interface ISecretsClient
                    {
                        System.Threading.Tasks.Task<string> GetSecretAsync(string secretName);
                        System.Threading.Tasks.Task<byte[]> GetCertificateAsync(string certificateName);
                    }
                }
                """
            )
        )
    );

    // What v9 has of the same: nothing.
    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", "namespace Altinn.App.Core.Features { public interface IAny { } }"))
    );

    private static TestApp App(params (string Path, string Code)[] files) =>
        files.Aggregate(
            TestApp.Empty().WithFile("App/GlobalUsings.cs", GlobalUsings),
            (app, file) => app.WithFile(file.Path, file.Code)
        );

    private static Task<UpgradeRun> Run(TestApp app, bool compiled) =>
        UpgradeRun.Of(V8App.Snapshot(app, compiled, () => _v8.Value), new SecretsClientCalls());

    private static void CompilesAgainstV9(UpgradeRun run, TestApp app)
    {
        var token = TestContext.Current.CancellationToken;
        var compilation = UpgradedApp.Compile(
            _v9.Value.WithoutCode,
            app.Paths.Select(path => CSharpSyntaxTree.ParseText(run.Text(path), cancellationToken: token))
        );
        Assert.Empty(
            compilation.GetDiagnostics(token).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
        );
    }

    private static IEnumerable<(FindingKind Kind, string Code, string Symbol, int Line)> Found(UpgradeRun run) =>
        run.Step(Id)
            .Findings.SelectMany(finding =>
                finding.Evidence.Select(evidence => (finding.Kind, finding.Code, evidence.Symbol, evidence.Line))
            );

    [Fact]
    public async Task WithTheProjectReadsTheSecretsFromConfigurationUnderTheirKeys()
    {
        var app = App(
            (
                "App/logic/Client.cs",
                """
                using Altinn.App.Core.Internal.Secrets;

                namespace App.Logic;

                public static class Names
                {
                    public const string Shared = "Shared-ApiKey";
                }

                public class Client
                {
                    private readonly ISecretsClient _secrets;
                    private readonly string _secretName = "Section--Code";

                    public Client(ISecretsClient secrets)
                    {
                        _secrets = secrets;
                    }

                    public async Task<string> Run()
                    {
                        string key = await _secrets.GetSecretAsync("Section--Key");
                        var shared = await _secrets.GetSecretAsync(
                            Names.Shared
                        ).ConfigureAwait(false);
                        string local = "Local-Key";
                        var code = await this._secrets.GetSecretAsync(_secretName);
                        return key + shared + code + _secrets.GetSecretAsync(local).Result;
                    }

                    public string Blocking() => _secrets.GetSecretAsync("Blocking").GetAwaiter().GetResult();
                }

                public class Primary(ISecretsClient? secrets)
                {
                    public async Task<string?> Run() => await secrets.GetSecretAsync("Own--Key");
                }
                """
            )
        );

        var run = await Run(app, compiled: true);

        Assert.Equal(
            """
            namespace App.Logic;

            public static class Names
            {
                public const string Shared = "Shared-ApiKey";
            }

            public class Client
            {
                private readonly IConfiguration _secrets;
                private readonly string _secretName = "Section--Code";

                public Client(IConfiguration secrets)
                {
                    _secrets = secrets;
                }

                public async Task<string> Run()
                {
                    string key = _secrets["Section:Key"];
                    var shared = _secrets[Names.Shared];
                    string local = "Local-Key";
                    var code = this._secrets["Section:Code"];
                    return key + shared + code + _secrets[local];
                }

                public string Blocking() => _secrets["Blocking"];
            }

            public class Primary(IConfiguration? secrets)
            {
                public async Task<string?> Run() => secrets["Own:Key"];
            }
            """,
            run.Text("App/logic/Client.cs")
        );
        Assert.Equal(
            [
                (FindingKind.Changed, Rewrite, "ISecretsClient", 12),
                (FindingKind.Changed, Rewrite, "GetSecretAsync", 22),
                (FindingKind.Changed, Rewrite, "GetSecretAsync", 23),
                (FindingKind.Changed, Rewrite, "GetSecretAsync", 27),
                (FindingKind.Changed, Rewrite, "GetSecretAsync", 28),
                (FindingKind.Changed, Rewrite, "GetSecretAsync", 31),
                (FindingKind.Changed, Rewrite, "GetSecretAsync", 36),
            ],
            Found(run)
        );
        CompilesAgainstV9(run, app);
    }

    [Fact]
    public async Task WithTheProjectLeavesForAPersonWhatItCannotBeSureOf()
    {
        var app = App(
            (
                "App/logic/Client.cs",
                """
                using Altinn.App.Core.Internal.Secrets;

                public class Settings
                {
                    public string Name { get; set; } = "";
                }

                public class Client(ISecretsClient secrets, Settings settings, IServiceProvider services)
                {
                    private string _changing = "First";

                    public async Task<string> Run()
                    {
                        _changing = "Second";
                        string name = "Local";
                        name = settings.Name;
                        Task<string> pending = secrets.GetSecretAsync("Pending");
                        return await secrets.GetSecretAsync(settings.Name)
                            + await secrets.GetSecretAsync(_changing)
                            + await secrets.GetSecretAsync(name)
                            + await secrets.GetSecretAsync("Not_A_Name")
                            + await secrets?.GetSecretAsync("Conditional")!
                            + await services.GetRequiredService<ISecretsClient>().GetSecretAsync("Resolved")
                            + await pending;
                    }
                }
                """
            )
        );

        var run = await Run(app, compiled: true);

        var text = run.Text("App/logic/Client.cs");
        Assert.Contains("public class Client(IConfiguration secrets,", text, StringComparison.Ordinal);
        Assert.Contains("using Altinn.App.Core.Internal.Secrets;", text, StringComparison.Ordinal);
        Assert.Equal(7, text.Split("GetSecretAsync(").Length - 1);
        Assert.Equal(
            [
                (FindingKind.Manual, Manual, "GetSecretAsync", 17),
                (FindingKind.Manual, Manual, "GetSecretAsync", 18),
                (FindingKind.Manual, Manual, "GetSecretAsync", 19),
                (FindingKind.Manual, Manual, "GetSecretAsync", 20),
                (FindingKind.Manual, Manual, "GetSecretAsync", 21),
                (FindingKind.Manual, Manual, "GetSecretAsync", 22),
                (FindingKind.Manual, Manual, "GetSecretAsync", 23),
                (FindingKind.Changed, Rewrite, "ISecretsClient", 8),
            ],
            Found(run)
        );
        Assert.Contains(
            run.Step(Id).Findings,
            finding => finding.Message.Contains("cannot tell the name of the secret", StringComparison.Ordinal)
        );
        Assert.Contains(
            run.Step(Id).Findings,
            finding => finding.Message.Contains("configuration[\"Pending\"]", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task WithTheProjectANameIsSureWhenNothingInTheAppChangesTheFieldOrLocalItIsIn()
    {
        var app = App(
            (
                "App/logic/Keys.cs",
                """
                public static class Keys
                {
                    public static string Fixed = "Section--Fixed";
                    public static string Changed = "Changed";
                    public static readonly string Chained = Fixed;
                }

                public static class Changer
                {
                    public static void Change() => Keys.Changed = "Other";
                }
                """
            ),
            (
                "App/logic/Client.cs",
                """
                using Altinn.App.Core.Internal.Secrets;

                public class Client(ISecretsClient secrets)
                {
                    public async Task<string> Run()
                    {
                        var local = Keys.Chained;
                        return await secrets.GetSecretAsync(Keys.Fixed)
                            + await secrets.GetSecretAsync(local)
                            + await secrets.GetSecretAsync(Keys.Changed);
                    }
                }
                """
            ),
            (
                "App/logic/Unused.cs",
                """
                using Altinn.App.Core.Internal.Secrets;

                public class Unused { }
                """
            )
        );

        var run = await Run(app, compiled: true);

        Assert.Equal(
            """
            public class Client(IConfiguration secrets)
            {
                public async Task<string> Run()
                {
                    var local = Keys.Chained;
                    return secrets["Section:Fixed"]
                        + secrets["Section:Fixed"]
                        + await secrets.GetSecretAsync(Keys.Changed);
                }
            }
            """,
            run.Text("App/logic/Client.cs")
        );
        Assert.Equal("public class Unused { }", run.Text("App/logic/Unused.cs"));
        Assert.Contains(
            run.Step(Id).Findings,
            finding => finding.Code == "csharp.rewrite.secretsNamespace" && finding.Kind == FindingKind.Changed
        );
        Assert.Contains(
            run.Step(Id).Findings,
            finding => finding.Code == Manual && finding.Message.Contains("Keys.Changed", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task AFileThatImplementsTheClientIsLeftWhole()
    {
        const string code = """
            using Altinn.App.Core.Internal.Secrets;

            public class LocalSecrets : ISecretsClient
            {
                private readonly ISecretsClient _inner;

                public LocalSecrets(ISecretsClient inner) => _inner = inner;

                public Task<string> GetSecretAsync(string secretName) => _inner.GetSecretAsync("Fixed");

                public Task<byte[]> GetCertificateAsync(string certificateName) => Task.FromResult(new byte[0]);
            }
            """;

        var run = await Run(App(("App/logic/LocalSecrets.cs", code)), compiled: true);

        Assert.Equal(code, run.Text("App/logic/LocalSecrets.cs"));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.secretsClientImplementation", FindingKind.Manual), (finding.Code, finding.Kind));
    }

    [Fact]
    public async Task WithoutTheProjectReadsOnlyLiteralNamesOnWhatTheTypeDeclares()
    {
        var app = App(
            (
                "App/logic/Client.cs",
                """
                using Altinn.App.Core.Internal.Secrets;

                public class Client
                {
                    private const string Name = "Constant";
                    private readonly ISecretsClient _secrets;

                    public Client(ISecretsClient secrets) => _secrets = secrets;

                    public async Task<string> Run() =>
                        await _secrets.GetSecretAsync("Section--Key") + await _secrets.GetSecretAsync(Name);
                }
                """
            ),
            (
                "App/logic/Other.cs",
                """
                public class Other(ISecretsClient secrets)
                {
                    public async Task<string> Run() => await secrets.GetSecretAsync("Unimported");
                }
                """
            )
        );

        var run = await Run(app, compiled: false);

        Assert.Equal(
            """
            public class Client
            {
                private const string Name = "Constant";
                private readonly IConfiguration _secrets;

                public Client(IConfiguration secrets) => _secrets = secrets;

                public async Task<string> Run() =>
                    _secrets["Section:Key"] + await _secrets.GetSecretAsync(Name);
            }
            """,
            run.Text("App/logic/Client.cs")
        );
        Assert.Equal(app.ReadText("App/logic/Other.cs"), run.Text("App/logic/Other.cs"));
        Assert.Equal(
            [
                (FindingKind.Manual, Manual, "GetSecretAsync", 11),
                (FindingKind.Changed, Rewrite, "ISecretsClient", 6),
                (FindingKind.Changed, Rewrite, "GetSecretAsync", 11),
            ],
            Found(run)
        );
    }

    [Fact]
    public async Task LeavesAnAppWithoutTheClientAlone()
    {
        const string code = """
            public class SecretClient
            {
                public Task<string> GetSecretAsync(string name) => Task.FromResult(name);
            }

            public class User(SecretClient client)
            {
                public async Task<string> Run() => await client.GetSecretAsync("Name");
            }
            """;

        var run = await Run(App(("App/logic/User.cs", code)), compiled: true);

        Assert.Equal(code, run.Text("App/logic/User.cs"));
        Assert.Empty(run.Step(Id).Findings);
    }
}
