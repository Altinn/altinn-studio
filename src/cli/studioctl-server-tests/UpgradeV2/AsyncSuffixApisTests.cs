using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.UpgradeV2;

public sealed class AsyncSuffixApisTests
{
    private const string Id = "csharp.asyncSuffixApis";

    // The usings a project of an app has without writing them.
    private const string GlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Net.Http;
        global using System.Threading.Tasks;
        """;

    private const string Common = """
        namespace Altinn.App.Core.Models
        {
            public sealed class AppOptions { }
        }

        namespace Altinn.App.Core.Helpers
        {
            public enum RowRemovalOption { DeleteRow, SetToNull }
        }

        namespace Altinn.App.Core.Internal.Expressions
        {
            public sealed class LayoutEvaluatorState { }
        }

        """;

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                Common
                    + """
                    namespace Altinn.App.Core.Features
                    {
                        public interface IAppOptionsProvider
                        {
                            string Id { get; }
                            System.Threading.Tasks.Task<Altinn.App.Core.Models.AppOptions> GetAppOptionsAsync(
                                string? language, System.Collections.Generic.Dictionary<string, string> keyValuePairs);
                        }

                        public interface IProcessExclusiveGateway
                        {
                            string GatewayId { get; }
                            System.Threading.Tasks.Task<System.Collections.Generic.List<string>> FilterAsync(
                                System.Collections.Generic.List<string> outgoingFlows);
                        }
                    }

                    namespace Altinn.App.Core.Helpers
                    {
                        public static class JsonSerializerPermissive
                        {
                            public static System.Threading.Tasks.Task<T> DeserializeAsync<T>(System.Net.Http.HttpContent content) => null!;
                        }
                    }

                    namespace Altinn.App.Core.Internal.Secrets
                    {
                        public interface ISecretsClient
                        {
                            System.Threading.Tasks.Task<string> GetSecretAsync(string secretName);
                        }
                    }

                    namespace Altinn.App.Core.Internal.Expressions
                    {
                        public static class LayoutEvaluator
                        {
                            public static void RemoveHiddenData(LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption option) { }
                            public static System.Threading.Tasks.Task RemoveHiddenDataAsync(
                                LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption option) => null!;
                            public static System.Threading.Tasks.Task RemoveHiddenDataAsync(
                                LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption option, bool evaluateRemoveWhenHidden) => null!;
                        }
                    }
                    """
            )
        )
    );

    // What v9 has of the same: no Async suffix, and no RemoveHiddenData without evaluateRemoveWhenHidden. The
    // argument for the option is removed by a later migration, so this one keeps it.
    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                Common
                    + """
                    namespace Altinn.App.Core.Features
                    {
                        public interface IAppOptionsProvider
                        {
                            string Id { get; }
                            System.Threading.Tasks.Task<Altinn.App.Core.Models.AppOptions> GetAppOptions(
                                string? language, System.Collections.Generic.Dictionary<string, string> keyValuePairs);
                        }

                        public interface IProcessExclusiveGateway
                        {
                            string GatewayId { get; }
                            System.Threading.Tasks.Task<System.Collections.Generic.List<string>> Filter(
                                System.Collections.Generic.List<string> outgoingFlows);
                        }
                    }

                    namespace Altinn.App.Core.Helpers
                    {
                        public static class JsonSerializerPermissive
                        {
                            public static System.Threading.Tasks.Task<T> Deserialize<T>(System.Net.Http.HttpContent content) => null!;
                        }
                    }

                    namespace Altinn.App.Core.Internal.Secrets
                    {
                        public interface ISecretsClient
                        {
                            System.Threading.Tasks.Task<string> GetSecret(string secretName);
                        }
                    }

                    namespace Altinn.App.Core.Internal.Expressions
                    {
                        public static class LayoutEvaluator
                        {
                            public static System.Threading.Tasks.Task RemoveHiddenData(
                                LayoutEvaluatorState state, Altinn.App.Core.Helpers.RowRemovalOption option, bool evaluateRemoveWhenHidden) => null!;
                        }
                    }
                    """
            )
        )
    );

    private static TestApp App(params (string Path, string Code)[] files) =>
        files.Aggregate(
            TestApp.Empty().WithFile("App/GlobalUsings.cs", GlobalUsings),
            (app, file) => app.WithFile(file.Path, file.Code)
        );

    private static Task<UpgradeRun> Run(TestApp app, bool compiled)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(compiled ? snapshot.Given(V8Project.Value, _v8.Value) : snapshot, new AsyncSuffixApis());
    }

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

    [Fact]
    public async Task WithTheProjectRenamesCallsOfTheLibraryAndLeavesThoseOfOtherLibraries()
    {
        var app = App(
            (
                "App/logic/PlatformClient.cs",
                """
                using System.Net.Http.Json;
                using System.Text.Json;
                using Altinn.App.Core.Helpers;
                using Altinn.App.Core.Internal.Secrets;

                public class PlatformClient(HttpClient httpClient, ISecretsClient secrets)
                {
                    public async Task<string> Run()
                    {
                        using var response = await httpClient.GetAsync("https://example.com");
                        var permissive = await JsonSerializerPermissive.DeserializeAsync<string>(response.Content);
                        var strict = await JsonSerializer.DeserializeAsync<string>(await response.Content.ReadAsStreamAsync());
                        var secret = await secrets?.GetSecretAsync("apikey")!;
                        return permissive + strict + secret;
                    }
                }
                """
            )
        );

        var run = await Run(app, compiled: true);

        Assert.Equal(
            """
            using System.Net.Http.Json;
            using System.Text.Json;
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Secrets;

            public class PlatformClient(HttpClient httpClient, ISecretsClient secrets)
            {
                public async Task<string> Run()
                {
                    using var response = await httpClient.GetAsync("https://example.com");
                    var permissive = await JsonSerializerPermissive.Deserialize<string>(response.Content);
                    var strict = await JsonSerializer.DeserializeAsync<string>(await response.Content.ReadAsStreamAsync());
                    var secret = await secrets?.GetSecret("apikey")!;
                    return permissive + strict + secret;
                }
            }
            """,
            run.Text("App/logic/PlatformClient.cs")
        );
        var findings = run.Step(Id).Findings;
        Assert.All(
            findings,
            finding =>
                Assert.Equal(("csharp.rewrite.removeAsyncSuffix", FindingKind.Changed), (finding.Code, finding.Kind))
        );
        Assert.Equal(
            [("DeserializeAsync", 11), ("GetSecretAsync", 13)],
            findings.SelectMany(finding => finding.Evidence).Select(evidence => (evidence.Symbol, evidence.Line))
        );
        CompilesAgainstV9(run, app);
    }

    [Fact]
    public async Task WithTheProjectAnImplementationIsRenamedWithItsCallsAndNameof()
    {
        var app = App(
            (
                "App/logic/Caller.cs",
                """
                public class Caller
                {
                    public Task<List<string>> Run(RouteGateway gateway) => gateway.FilterAsync([]);
                }
                """
            ),
            (
                "App/logic/RouteGateway.cs",
                """
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models;

                public class RouteGateway : IProcessExclusiveGateway
                {
                    public string GatewayId => nameof(IProcessExclusiveGateway.FilterAsync);

                    public Task<List<string>> FilterAsync(List<string> outgoingFlows) => Task.FromResult(outgoingFlows);
                }

                public class CountryOptions : IAppOptionsProvider
                {
                    public string Id => "countries";

                    Task<AppOptions> IAppOptionsProvider.GetAppOptionsAsync(
                        string? language,
                        Dictionary<string, string> keyValuePairs
                    ) => Task.FromResult(new AppOptions());
                }

                public class Unrelated
                {
                    public Task<int> FilterAsync(int value) => Task.FromResult(value);
                    public Task<int> Use() => FilterAsync(1);
                }
                """
            )
        );

        var run = await Run(app, compiled: true);

        Assert.Contains("gateway.Filter([])", run.Text("App/logic/Caller.cs"), StringComparison.Ordinal);
        Assert.Equal(
            """
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models;

            public class RouteGateway : IProcessExclusiveGateway
            {
                public string GatewayId => nameof(IProcessExclusiveGateway.Filter);

                public Task<List<string>> Filter(List<string> outgoingFlows) => Task.FromResult(outgoingFlows);
            }

            public class CountryOptions : IAppOptionsProvider
            {
                public string Id => "countries";

                Task<AppOptions> IAppOptionsProvider.GetAppOptions(
                    string? language,
                    Dictionary<string, string> keyValuePairs
                ) => Task.FromResult(new AppOptions());
            }

            public class Unrelated
            {
                public Task<int> FilterAsync(int value) => Task.FromResult(value);
                public Task<int> Use() => FilterAsync(1);
            }
            """,
            run.Text("App/logic/RouteGateway.cs")
        );
        CompilesAgainstV9(run, app);
    }

    [Fact]
    public async Task WithoutTheProjectRenamesTheMethodsOfATypeThatImplementsTheInterface()
    {
        const string code = """
            using Altinn.App.Core.Features;

            public class CountryOptions : IAppOptionsProvider
            {
                public string Id => "countries";

                public Task<AppOptions> GetAppOptionsAsync(string? language, Dictionary<string, string> keyValuePairs) =>
                    Task.FromResult(new AppOptions());

                Task<AppOptions> IAppOptionsProvider.GetAppOptionsAsync(string? language, Dictionary<string, string> keyValuePairs) =>
                    Task.FromResult(new AppOptions());
            }

            public class RouteGateway : Altinn.App.Core.Features.IProcessExclusiveGateway
            {
                public string GatewayId => "Gateway_1";

                public Task<List<string>> FilterAsync(List<string> outgoingFlows) => Task.FromResult(outgoingFlows);
            }
            """;

        var run = await Run(App(("App/logic/Providers.cs", code)), compiled: false);

        Assert.Equal(
            code.Replace("> GetAppOptionsAsync(", "> GetAppOptions(", StringComparison.Ordinal)
                .Replace(".GetAppOptionsAsync(", ".GetAppOptions(", StringComparison.Ordinal)
                .Replace("Task<List<string>> FilterAsync(", "Task<List<string>> Filter(", StringComparison.Ordinal),
            run.Text("App/logic/Providers.cs")
        );
        Assert.Equal(
            [
                ("csharp.rewrite.removeAsyncSuffix", "GetAppOptionsAsync"),
                ("csharp.rewrite.removeAsyncSuffix", "FilterAsync"),
            ],
            run.Step(Id).Findings.Select(finding => (finding.Code, finding.Evidence[0].Symbol))
        );
    }

    [Fact]
    public async Task WithoutTheProjectAnInterfaceTheAppHasOfTheSameNameLeavesTheName()
    {
        const string code = """
            using Altinn.App.Core.Features;

            namespace Mine;

            public interface IProcessExclusiveGateway { }

            public class Own : IProcessExclusiveGateway
            {
                public Task<int> FilterAsync(int value) => Task.FromResult(value);
            }
            """;

        var run = await Run(App(("App/logic/Own.cs", code)), compiled: false);

        Assert.Equal(code, run.Text("App/logic/Own.cs"));
        Assert.Equal("csharp.rewrite.checkAsyncSuffix", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Fact]
    public async Task WithoutTheProjectListsOtherPlacesInAFileThatNamesATypeOfTheLibrary()
    {
        var app = App(
            (
                "App/logic/SecretUser.cs",
                """
                using Altinn.App.Core.Helpers;

                public class SecretUser(ISecretsClient secrets, CountryOptions options, HttpContent content)
                {
                    public Task<string> Secret() => secrets.GetSecretAsync("apikey");
                    public Task<AppOptions> Options() => options.GetAppOptionsAsync(null, new());
                    public Task<string> Read() => JsonSerializerPermissive.DeserializeAsync<string>(content);
                }
                """
            ),
            (
                "App/logic/KeyVaultUser.cs",
                """
                public class KeyVaultUser(SecretClient client)
                {
                    public Task<string> Secret() => client.GetSecretAsync("apikey");
                }
                """
            )
        );

        var run = await Run(app, compiled: false);

        Assert.Contains(
            "JsonSerializerPermissive.Deserialize<string>(content);",
            run.Text("App/logic/SecretUser.cs"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "secrets.GetSecretAsync(\"apikey\")",
            run.Text("App/logic/SecretUser.cs"),
            StringComparison.Ordinal
        );
        Assert.Equal(app.ReadText("App/logic/KeyVaultUser.cs"), run.Text("App/logic/KeyVaultUser.cs"));
        // The call on the app's own type names no type of the library that has the method.
        Assert.Equal(
            [
                (FindingKind.Changed, "csharp.rewrite.removeAsyncSuffix", "DeserializeAsync", 7),
                (FindingKind.Warning, "csharp.rewrite.checkAsyncSuffix", "GetSecretAsync", 5),
            ],
            run.Step(Id)
                .Findings.Select(finding =>
                    (finding.Kind, finding.Code, finding.Evidence[0].Symbol, finding.Evidence[0].Line)
                )
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveHiddenDataGetsTheArgumentTheOverloadsOfV8Passed(bool compiled)
    {
        var app = App(
            (
                "App/logic/HiddenData.cs",
                """
                using Altinn.App.Core.Helpers;
                using Altinn.App.Core.Internal.Expressions;

                public class HiddenData
                {
                    public async Task Clean(LayoutEvaluatorState state)
                    {
                        await LayoutEvaluator.RemoveHiddenDataAsync(state, RowRemovalOption.SetToNull);
                        await LayoutEvaluator.RemoveHiddenDataAsync(state, RowRemovalOption.DeleteRow, evaluateRemoveWhenHidden: true);
                        await LayoutEvaluator.RemoveHiddenDataAsync(
                            state,
                            RowRemovalOption.DeleteRow
                        );
                        LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.DeleteRow); // synchronous
                    }

                    public void CleanSync(LayoutEvaluatorState state) =>
                        LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.SetToNull);
                }
                """
            )
        );

        var run = await Run(app, compiled);

        Assert.Equal(
            """
            using Altinn.App.Core.Helpers;
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public async Task Clean(LayoutEvaluatorState state)
                {
                    await LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.SetToNull, evaluateRemoveWhenHidden: false);
                    await LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.DeleteRow, evaluateRemoveWhenHidden: true);
                    await LayoutEvaluator.RemoveHiddenData(
                        state,
                        RowRemovalOption.DeleteRow,
                        evaluateRemoveWhenHidden: false
                    );
                    await LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.DeleteRow, evaluateRemoveWhenHidden: false); // synchronous
                }

                public void CleanSync(LayoutEvaluatorState state) =>
                    LayoutEvaluator.RemoveHiddenData(state, RowRemovalOption.SetToNull);
            }
            """,
            run.Text("App/logic/HiddenData.cs")
        );
        var manual = Assert.Single(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Manual);
        Assert.Equal(("csharp.rewrite.replaceSyncRemoveHiddenData", 18), (manual.Code, manual.Evidence[0].Line));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesRemoveHiddenDataAsV9HasIt(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Internal.Expressions;

            public class HiddenData
            {
                public async Task Clean(LayoutEvaluatorState state) =>
                    await LayoutEvaluator.RemoveHiddenData(state, evaluateRemoveWhenHidden: false);

                public Task Literal(LayoutEvaluatorState state) => LayoutEvaluator.RemoveHiddenData(state, true);

                public Task Variable(LayoutEvaluatorState state, bool evaluate)
                {
                    return LayoutEvaluator.RemoveHiddenData(state, evaluate);
                }
            }
            """;

        var run = await Run(App(("App/logic/HiddenData.cs", code)), compiled);

        Assert.Equal(code, run.Text("App/logic/HiddenData.cs"));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task ASynchronousRemoveHiddenDataThatCannotBeAwaitedIsForAPerson()
    {
        const string code = """
            using static Altinn.App.Core.Internal.Expressions.LayoutEvaluator;

            public class HiddenData
            {
                private readonly object _gate = new();

                public async Task Locked(object state, object option)
                {
                    await Task.Yield();
                    lock (_gate)
                    {
                        RemoveHiddenData(state, option);
                    }
                }

                public async Task UnsafeBlock(object state, object option)
                {
                    await Task.Yield();
                    unsafe
                    {
                        RemoveHiddenData(state, option);
                    }
                }

                public async unsafe Task UnsafeMethod(object state, object option)
                {
                    await Task.Yield();
                    RemoveHiddenData(state, option);
                }

                public void Synchronous(object state, object option) => RemoveHiddenData(state, option);
            }

            public class Own
            {
                public void Run(object state, object option) => RemoveHiddenData(state, option);

                private static void RemoveHiddenData(object state, object option) { }
            }
            """;

        var run = await Run(App(("App/logic/HiddenData.cs", code)), compiled: false);

        Assert.Equal(code, run.Text("App/logic/HiddenData.cs"));
        Assert.All(
            run.Step(Id).Findings,
            finding =>
                Assert.Equal(
                    ("csharp.rewrite.replaceSyncRemoveHiddenData", FindingKind.Manual),
                    (finding.Code, finding.Kind)
                )
        );
        Assert.Equal([12, 21, 28, 31], run.Step(Id).Findings.Select(finding => finding.Evidence[0].Line));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesStringsAsTheyAre(bool compiled)
    {
        const string code = """
            using Altinn.App.Core.Features;

            public class Tracing
            {
                public string Name => "IAppOptionsProvider.GetAppOptionsAsync";
            }
            """;

        var run = await Run(App(("App/logic/Tracing.cs", code)), compiled);

        Assert.Equal(code, run.Text("App/logic/Tracing.cs"));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WithTheProjectACallInAFileAfterTheImplementationIsStillRenamed()
    {
        var app = App(
            (
                "App/logic/First.cs",
                """
                using Altinn.App.Core.Features;

                public class RouteGateway : IProcessExclusiveGateway
                {
                    public string GatewayId => "Gateway_1";

                    public Task<List<string>> FilterAsync(List<string> outgoingFlows) => Task.FromResult(outgoingFlows);
                }
                """
            ),
            (
                "App/logic/Second.cs",
                """
                public class GatewayCaller
                {
                    public Task<List<string>> Run(RouteGateway gateway) => gateway.FilterAsync([]);
                }
                """
            )
        );

        var run = await Run(app, compiled: true);

        Assert.Contains("gateway.Filter([])", run.Text("App/logic/Second.cs"), StringComparison.Ordinal);
        CompilesAgainstV9(run, app);
    }

    [Fact]
    public async Task WithoutTheProjectUnimportedRemoveHiddenDataAsyncIsListedAndQualifiedSyncIsReported()
    {
        const string code = """
            public class HiddenData
            {
                public Task Clean(object state, object option) =>
                    LayoutEvaluator.RemoveHiddenDataAsync(state, option);

                public void CleanSync(object state, object option) =>
                    Altinn.App.Core.Internal.Expressions.LayoutEvaluator.RemoveHiddenData(state, option);

                public void Own(object state, object option) => RemoveHiddenData(state, option);

                private static void RemoveHiddenData(object state, object option) { }
            }
            """;

        var run = await Run(App(("App/logic/HiddenData.cs", code)), compiled: false);

        Assert.Equal(code, run.Text("App/logic/HiddenData.cs"));
        var warning = Assert.Single(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Warning);
        Assert.Equal(("csharp.rewrite.checkAsyncSuffix", 4), (warning.Code, warning.Evidence[0].Line));
        Assert.Contains("evaluateRemoveWhenHidden: false", warning.Message, StringComparison.Ordinal);
        var manual = Assert.Single(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Manual);
        Assert.Equal(("csharp.rewrite.replaceSyncRemoveHiddenData", 7), (manual.Code, manual.Evidence[0].Line));
    }

    [Fact]
    public async Task WithoutTheProjectLeavesCallsWhenAUsingAliasOrMemberShadowsTheStaticClass()
    {
        const string aliased = """
            using Altinn.App.Core.Helpers;
            using JsonSerializerPermissive = System.Text.Json.JsonSerializer;

            public class Aliased
            {
                public async Task<int> Read(System.IO.Stream json) =>
                    await JsonSerializerPermissive.DeserializeAsync<int>(json);
            }
            """;
        const string shadowed = """
            using Altinn.App.Core.Helpers;

            public class Reader
            {
                public Task<string> DeserializeAsync(string text) => Task.FromResult(text);
            }

            public class Shadowed(Reader JsonSerializerPermissive)
            {
                public Task<string> Read(string json) => JsonSerializerPermissive.DeserializeAsync(json);
            }
            """;
        var app = App(("App/logic/Aliased.cs", aliased), ("App/logic/Shadowed.cs", shadowed));

        var run = await Run(app, compiled: false);

        Assert.Equal(aliased, run.Text("App/logic/Aliased.cs"));
        Assert.Equal(shadowed, run.Text("App/logic/Shadowed.cs"));
        Assert.All(
            run.Step(Id).Findings,
            finding =>
                Assert.Equal(("csharp.rewrite.checkAsyncSuffix", FindingKind.Warning), (finding.Code, finding.Kind))
        );
        CompilesAgainstV9(run, app);
    }
}
