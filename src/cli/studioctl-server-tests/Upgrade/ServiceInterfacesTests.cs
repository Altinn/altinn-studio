using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// A class is either gone from the app afterwards, with the result compiling against v9, or left exactly as it was for
/// <see cref="RemovedServiceApis.ServiceTypes"/> to report.
/// </summary>
public sealed class ServiceInterfacesTests
{
    private const string Id = "csharp.serviceInterfaces";
    private const string Program = "App/Program.cs";
    private const string Handler = "App/logic/Handler.cs";

    // The services with the classes public, as in v8, or internal, as in v9.
    private static string Library(bool v9)
    {
        var visibility = v9 ? "internal" : "public";
        return $$"""
            #nullable enable
            using System;
            using System.Threading.Tasks;

            namespace Altinn.App.Core.Internal.Data
            {
                public interface IDataClient
                {
                    Task<object> GetFormData(Guid instanceGuid, Type type);
                    Task DeleteData(Guid instanceGuid, Guid dataGuid, bool delay = false);
                }
            }

            namespace Altinn.App.Core.Infrastructure.Clients.Storage
            {
                {{visibility}} class DataClient : Altinn.App.Core.Internal.Data.IDataClient
                {
                    public Task<object> GetFormData(Guid instanceGuid, Type type) => Task.FromResult(new object());
                    public Task DeleteData(Guid instanceGuid, Guid dataGuid, bool delay = true) => Task.CompletedTask;
                    public void Flush() { }
                }
            }

            namespace Altinn.App.Core.Internal.Pdf
            {
                public interface IPdfService
                {
                    Task<byte[]> GeneratePdf(string taskId);
                }

                {{visibility}} class PdfService : IPdfService
                {
                    public Task<byte[]> GeneratePdf(string taskId) => Task.FromResult(Array.Empty<byte>());
                }
            }

            namespace Altinn.App.Core.Internal.App
            {
                public interface IAppResources
                {
                    string GetLayouts();
                }
            }

            namespace Altinn.App.Core.Implementation
            {
                {{visibility}} class AppResourcesSI : Altinn.App.Core.Internal.App.IAppResources
                {
                    public string GetLayouts() => "";
                }
            }

            namespace Altinn.App.Core.Internal.Profile
            {
                public interface IProfileClient
                {
                    Task<object?> GetUserProfile(int userId);
                }
            }

            namespace Altinn.App.Core.Infrastructure.Clients.Profile
            {
                {{visibility}} class ProfileClient : Altinn.App.Core.Internal.Profile.IProfileClient
                {
                    public Task<object?> GetUserProfile(int userId) => Task.FromResult<object?>(null);
                }
            }
            """;
    }

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Library(v9: false)))
    );

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Library(v9: true)))
    );

    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Altinn.App.Core.Infrastructure.Clients.Storage;
        using Altinn.App.Core.Internal.Data;
        using Altinn.App.Core.Internal.Pdf;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.DependencyInjection.Extensions;

        """;

    private const string ProgramWithBothRegistrations =
        Usings
        + """
            public static class Program
            {
                public static void RegisterCustomAppServices(IServiceCollection services)
                {
                    services.AddTransient<Handler>();
                    // The data client
                    services.AddTransient<IDataClient, DataClient>();
                    services.AddTransient<DataClient>();
                }
            }
            """;

    private static TestApp App(params (string Path, string Code)[] files) =>
        files.Aggregate(TestApp.Empty(), (app, file) => app.WithFile(file.Path, file.Code));

    private static Task<UpgradeRun> Upgrade(params (string Path, string Code)[] files) =>
        Upgrade(V8App.Snapshot(App(files), compiled: true, () => _v8.Value));

    // With the check that reports what is left, which runs after every C# migration.
    private static Task<UpgradeRun> Upgrade(AppSnapshot app) =>
        UpgradeRun.Of(app, new ServiceInterfaces(), new RemovedApis(RemovedServiceApis.ServiceTypes));

    private static AppSnapshot Compiled(TestApp app, CSharpProject project) =>
        UpgradeRun.Snapshot(app).WithAnalysis(V8Code.Analysis, project);

    private static IEnumerable<Evidence> Reported(UpgradeRun run) =>
        run.Step("csharp.removedApis").Findings.SelectMany(finding => finding.Evidence);

    private static Evidence At(string path, int line, string symbol) => new(AppPath.Parse(path), line, symbol);

    private static void AssertCompilesAgainstV9(UpgradeRun run, params string[] paths) =>
        UpgradedApp.AssertCompiles(run, _v9.Value.WithoutCode, paths);

    private static void AssertUnchanged(UpgradeRun run, params (string Path, string Code)[] files)
    {
        Assert.Empty(run.Step(Id).Findings);
        foreach (var (path, code) in files)
            Assert.Equal(code, run.Text(path));
    }

    [Fact]
    public async Task RemovesARegistrationOfTheClassForItsInterface()
    {
        var run = await Upgrade(
            (
                Program,
                Usings
                    + """
                    public static class Program
                    {
                        public static void RegisterCustomAppServices(IServiceCollection services)
                        {
                            services.AddTransient<IDataClient, DataClient>();
                            services.TryAddTransient<IPdfService, PdfService>();
                            services.AddHttpClient<IDataClient, Altinn.App.Core.Infrastructure.Clients.Storage.DataClient>();
                            services.AddSingleton<Altinn.App.Core.Internal.App.IAppResources, Altinn.App.Core.Implementation.AppResourcesSI>();
                            services.AddHttpClient("reports");
                        }
                    }
                    #if LEGACY
                    // An escape that is no character: \UFFFFFFFF
                    #endif
                    """
            )
        );

        Assert.Equal(
            Usings
                + """
                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        services.AddHttpClient("reports");
                    }
                }
                #if LEGACY
                // An escape that is no character: \UFFFFFFFF
                #endif
                """,
            run.Text(Program)
        );
        AssertCompilesAgainstV9(run, Program);
        var removed = run.Step(Id)
            .Findings.Where(finding => finding.Code == "csharp.rewrite.removeServiceRegistration");
        Assert.All(removed, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Contains(
            At(Program, 12, "services.AddTransient<IDataClient, DataClient>()"),
            removed.SelectMany(finding => finding.Evidence)
        );
        Assert.Equal(3, removed.Count());
        Assert.Empty(Reported(run));
    }

    [Theory]
    [InlineData("services.AddSingleton<IPdfService, PdfService>();")]
    [InlineData("services.AddSingleton<DataClient>();")]
    [InlineData("services.AddScoped<IDataClient, DataClient>();")]
    [InlineData(
        "services.AddTransient<Altinn.App.Core.Internal.App.IAppResources, Altinn.App.Core.Implementation.AppResourcesSI>();"
    )]
    public async Task LeavesARegistrationWithAnotherLifetimeThanTheLibraries(string registration)
    {
        // The app registers before the libraries do, so its lifetime can be the one in effect.
        var source =
            Usings
            + $$"""
                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        {{registration}}
                    }
                }
                """;

        var run = await Upgrade((Program, source));

        AssertUnchanged(run, (Program, source));
        Assert.Contains(Reported(run), place => place.Line == 12);
    }

    [Fact]
    public async Task LeavesProfileClient()
    {
        // IProfileClient resolves to a client that caches profiles, which the class does not.
        var source =
            Usings
            + """
                using Altinn.App.Core.Infrastructure.Clients.Profile;

                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        services.AddTransient<ProfileClient>();
                        services.AddTransient<ProfileLookup>();
                    }
                }

                public sealed class ProfileLookup(ProfileClient client)
                {
                    public Task<object?> Read(int userId) => client.GetUserProfile(userId);
                }
                """;

        var run = await Upgrade((Program, source));

        AssertUnchanged(run, (Program, source));
        Assert.Contains(
            Reported(run),
            place =>
                place.Symbol.StartsWith("ProfileClient (implements IProfileClient, which", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task ReplacesAClassUsedOnlyAsItsInterfaceEverywhere()
    {
        var run = await Upgrade(
            (Program, ProgramWithBothRegistrations),
            (
                Handler,
                Usings
                    + """
                    public class Handler
                    {
                        private readonly DataClient _dataClient;
                        private readonly Altinn.App.Core.Internal.Pdf.PdfService? _pdf;

                        public Handler(DataClient dataClient, IServiceProvider services)
                        {
                            ArgumentNullException.ThrowIfNull(dataClient);
                            _dataClient = dataClient ?? throw new ArgumentNullException(nameof(dataClient));
                            _pdf = services.GetRequiredService<PdfService>();
                            _ = services.GetService<DataClient>();
                        }

                        private DataClient Client => this._dataClient;

                        public async Task<object> Run(Guid instance)
                        {
                            if (_pdf is not null)
                                await _pdf.GeneratePdf("Task_1");
                            return await Read(Client, instance);
                        }

                        private static Task<object> Read(DataClient client, Guid instance) =>
                            client.GetFormData(instance, typeof(object));
                    }
                    """
            )
        );

        Assert.Equal(
            Usings
                + """
                public class Handler
                {
                    private readonly IDataClient _dataClient;
                    private readonly IPdfService? _pdf;

                    public Handler(IDataClient dataClient, IServiceProvider services)
                    {
                        ArgumentNullException.ThrowIfNull(dataClient);
                        _dataClient = dataClient ?? throw new ArgumentNullException(nameof(dataClient));
                        _pdf = services.GetRequiredService<IPdfService>();
                        _ = services.GetService<IDataClient>();
                    }

                    private IDataClient Client => this._dataClient;

                    public async Task<object> Run(Guid instance)
                    {
                        if (_pdf is not null)
                            await _pdf.GeneratePdf("Task_1");
                        return await Read(Client, instance);
                    }

                    private static Task<object> Read(IDataClient client, Guid instance) =>
                        client.GetFormData(instance, typeof(object));
                }
                """,
            run.Text(Handler)
        );
        // The comment above the registrations stays.
        Assert.Equal(
            Usings
                + """
                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        services.AddTransient<Handler>();
                        // The data client
                    }
                }
                """,
            run.Text(Program)
        );
        AssertCompilesAgainstV9(run, Program, Handler);
        var findings = run.Step(Id).Findings;
        var replaced = findings.Single(finding =>
            finding.Code == "csharp.rewrite.useServiceInterface"
            && finding.Message.StartsWith("Replaced DataClient", StringComparison.Ordinal)
        );
        Assert.Contains(At(Handler, 10, "DataClient"), replaced.Evidence);
        var removed = findings.Single(finding => finding.Code == "csharp.rewrite.removeServiceRegistration");
        Assert.Equal(
            [
                At(Program, 14, "services.AddTransient<IDataClient, DataClient>()"),
                At(Program, 15, "services.AddTransient<DataClient>()"),
            ],
            removed.Evidence
        );
        // Nothing of the classes is left to report.
        Assert.Empty(Reported(run));
    }

    [Theory]
    [InlineData("_dataClient.Flush();", "a member the interface does not have")]
    [InlineData("await _dataClient.DeleteData(instance, instance);", "a default the interface does not share")]
    [InlineData("var other = new DataClient();", "a class the app constructs")]
    [InlineData("Register(_dataClient);", "a type parameter inferred from the class")]
    [InlineData("object boxed = (DataClient)_dataClient;", "a cast to the class")]
    [InlineData("Func<DataClient> same = () => _dataClient;", "a use the migration does not know")]
    public async Task LeavesAClassUsedAsMoreThanItsInterface(string statement, string reason)
    {
        var handler =
            Usings
            + $$"""
                public class Handler
                {
                    private readonly DataClient _dataClient;

                    public Handler(DataClient dataClient) => _dataClient = dataClient;

                    public async Task Run(Guid instance)
                    {
                        await _dataClient.GetFormData(instance, typeof(object));
                        {{statement}}
                    }

                    private static void Register<T>(T service) { }
                }
                """;

        var run = await Upgrade((Program, ProgramWithBothRegistrations), (Handler, handler));

        Assert.True(run.Step(Id).Findings.Count == 0, reason);
        AssertUnchanged(run, (Program, ProgramWithBothRegistrations), (Handler, handler));
        Assert.Contains(At(Program, 15, "DataClient (implements IDataClient)"), Reported(run));
    }

    [Theory]
    [InlineData(
        """
            public void Run() => Pick(_dataClient);
            private static void Pick(DataClient client, int mode = 0) { }
            private static void Pick(IDataClient client) { }
            """
    )]
    [InlineData(
        """
            public string Run(IDataClient client) => Pick(client);
            private static string Pick(DataClient client) => "class";
            private static string Pick(IDataClient client, int unused = 0) => "interface";
            """
    )]
    public async Task KeepsTheClassForAMethodWithOverloadsThatTakesIt(string members)
    {
        // With the interface in place of the class, a call can pick another overload without an error.
        var handler =
            Usings
            + $$"""
                public class Handler
                {
                    private readonly DataClient _dataClient;

                    public Handler(DataClient dataClient) => _dataClient = dataClient;

                {{members}}
                }
                """;

        var run = await Upgrade((Program, ProgramWithBothRegistrations), (Handler, handler));

        AssertUnchanged(run, (Program, ProgramWithBothRegistrations), (Handler, handler));
    }

    [Fact]
    public async Task LeavesAnOptionalLookupOfAClassTheAppDoesNotRegister()
    {
        // The lookup finds nothing in v8, and would find the libraries' registration as the interface.
        var handler =
            Usings
            + """
                public class Handler(IServiceProvider services)
                {
                    public bool Enabled => services.GetService<DataClient>() is not null;
                }
                """;

        var run = await Upgrade((Handler, handler));

        AssertUnchanged(run, (Handler, handler));
    }

    [Fact]
    public async Task LeavesAnAppThatWrapsTheClass()
    {
        // With the parameter replaced, the wrapper would be handed itself.
        var source =
            Usings
            + """
                public class LoggingDataClient : IDataClient
                {
                    private readonly DataClient _inner;

                    public LoggingDataClient(DataClient inner) => _inner = inner;

                    public Task<object> GetFormData(Guid instanceGuid, Type type) => _inner.GetFormData(instanceGuid, type);

                    public Task DeleteData(Guid instanceGuid, Guid dataGuid, bool delay = false) =>
                        _inner.DeleteData(instanceGuid, dataGuid, delay);
                }

                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        services.AddTransient<DataClient>();
                        services.AddTransient<IDataClient, LoggingDataClient>();
                    }
                }
                """;

        var run = await Upgrade((Program, source));

        AssertUnchanged(run, (Program, source));
    }

    [Theory]
    [InlineData("services.AddTransient<IDataClient>(_ => null!);")]
    [InlineData("services.AddTransient(typeof(IDataClient), typeof(object));")]
    [InlineData("System.Collections.Generic.IEnumerable<IDataClient>? every = null;")]
    public async Task LeavesARegistrationBesideAnotherForTheInterface(string other)
    {
        // Removing the registration would let the other one win.
        var source =
            Usings
            + $$"""
                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        {{other}}
                        services.AddTransient<IDataClient, DataClient>();
                    }
                }
                """;

        var run = await Upgrade((Program, source));

        AssertUnchanged(run, (Program, source));
    }

    [Fact]
    public async Task KeepsTheClassWhereTheInterfaceHasAnotherName()
    {
        // The alias hides that the app removes what the libraries register.
        var source =
            "using Contract = Altinn.App.Core.Internal.Data.IDataClient;\n"
            + Usings
            + """
                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        services.AddTransient<IDataClient, DataClient>();
                        services.RemoveAll<Contract>();
                    }
                }
                """;

        var run = await Upgrade((Program, source));

        AssertUnchanged(run, (Program, source));
    }

    [Fact]
    public async Task RemovesARegistrationAmongTopLevelStatements()
    {
        // Top-level statements need an executable.
        var project = new CSharpProject(
            CSharpDocument.WithoutProject,
            _v8.Value.WithoutCode.WithOptions(new CSharpCompilationOptions(OutputKind.ConsoleApplication))
        );
        var app = App(
            (
                Program,
                Usings
                    + """
                    var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);
                    builder.Services.AddTransient<IDataClient, DataClient>();
                    Console.WriteLine(builder.Services.Count);
                    """
            )
        );

        var run = await Upgrade(Compiled(app, project));

        Assert.Equal(
            Usings
                + """
                var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);
                Console.WriteLine(builder.Services.Count);
                """,
            run.Text(Program)
        );
    }

    [Theory]
    [InlineData("public class Shared(DataClient dataClient) { public DataClient Client => dataClient; }")]
    [InlineData("#if LEGACY\npublic class Shared(DataClient dataClient) { }\n#endif")]
    [InlineData(
        "public static class Shared { public static void Clear(IServiceCollection services) => services.RemoveAll<IDataClient>(); }"
    )]
    public async Task KeepsTheClassWhenCodeOutsideTheAppThatTheProjectCompilesDependsOnIt(string shared)
    {
        // The project compiles the linked file, but the upgrade cannot change it.
        var linked = CSharpSyntaxTree.ParseText(
            Usings + shared,
            CSharpDocument.WithoutProject,
            "Shared/Shared.cs",
            cancellationToken: TestContext.Current.CancellationToken
        );
        var project = new CSharpProject(CSharpDocument.WithoutProject, _v8.Value.WithoutCode.AddSyntaxTrees(linked));
        var app = App((Program, ProgramWithBothRegistrations), (Handler, "public class Handler { }"));

        var run = await Upgrade(Compiled(app, project));

        AssertUnchanged(run, (Program, ProgramWithBothRegistrations));
    }

    [Theory]
    [InlineData("services.AddTransient<IDataClient, DataClient>().AddTransient<Program>();")]
    [InlineData("services.AddTransient<Program>().AddTransient<IDataClient, DataClient>();")]
    [InlineData("services.AddTransient<Program>().AddTransient<DataClient>();")]
    [InlineData("if (services.Count == 0) services.AddTransient<IDataClient, DataClient>();")]
    [InlineData(
        "services.AddTransient<IDataClient, DataClient>();\n#if LEGACY\nservices.AddTransient<DataClient>();\n#endif"
    )]
    [InlineData("services.AddTransient<IDataClient, DataClient>(_ => null!);")]
    [InlineData("services.AddTransient<object, DataClient>();")]
    [InlineData("var builder = services.AddHttpClient<IDataClient, DataClient>();")]
    [InlineData("services.AddHttpClient<DataClient>();")]
    [InlineData("var own = new ServiceCollection();\nown.AddTransient<IDataClient, DataClient>();")]
    [InlineData("var own = new ServiceCollection();\nvar mine = own;\nmine.AddTransient<IDataClient, DataClient>();")]
    [InlineData(
        "services.AddTransient<IDataClient, DataClient>();\n_ = ((IServiceProvider)null!).GetServices<IDataClient>();"
    )]
    [InlineData(
        "services.AddTransient<IDataClient, DataClient>();\n#if LEGACY\nservices.AddTransient<D\\u0061taClient>();\n#endif"
    )]
    [InlineData("services.AddTransient<IDataClient, DataClient>();\nRegistry.Default.AddTransient<DataClient>();")]
    [InlineData(
        "services.AddTransient<IDataClient, DataClient>();\n#if LEGACY\n_ = $\"{nameof(DataClient)}\";\n#endif"
    )]
    [InlineData(
        "services.AddTransient<IDataClient, DataClient>();\nservices.AddSingleton(new System.Net.Http.HttpClient());"
    )]
    [InlineData("services.AddTransient<IDataClient, DataClient>();\nservices.AddHttpClient(string.Empty);")]
    [InlineData(
        "services.AddSingleton<Altinn.App.Core.Internal.App.IAppResources, Altinn.App.Core.Implementation.AppResourcesSI>();\n#if LEGACY\nservices.RemoveAll<Altinn.App.Core.Internal.App.IAppResources>();\n#endif"
    )]
    [InlineData("services.AddTransient<IDataClient, DataClient>();\nservices.AddHttpClient(\"IDataClient\");")]
    public async Task LeavesARegistrationThatDoesMoreThanRepeatTheLibraries(string registration)
    {
        var source =
            Usings
            + $$"""
                public class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        {{registration}}
                    }
                }

                namespace Microsoft.Extensions.DependencyInjection
                {
                    public sealed class Registry
                    {
                        public static Registry Default { get; } = new();
                    }

                    public static class RegistryExtensions
                    {
                        public static void AddTransient<T>(this Registry registry) { }
                    }
                }
                """;

        var run = await Upgrade((Program, source));

        AssertUnchanged(run, (Program, source));
    }

    [Fact]
    public async Task ChangesAFileThatIsNotUtf8InItsEncoding()
    {
        var program =
            Usings
            + """
                // Registrerer tjenestene våre
                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        services.AddTransient<DataClient>(); // Dataklienten vår
                    }
                }
                """;
        var handler =
            Usings
            + """
                public class Handler(DataClient dataClient)
                {
                    public Task<object> Run(Guid instance) => dataClient.GetFormData(instance, typeof(object));
                }
                """;
        var app = TestApp.Empty().WithFile(Program, Encoding.Latin1.GetBytes(program)).WithFile(Handler, handler);

        var run = await Upgrade(V8App.Snapshot(app, compiled: true, () => _v8.Value));

        Assert.Equal(
            Encoding.Latin1.GetBytes(
                Usings
                    + """
                    // Registrerer tjenestene våre
                    public static class Program
                    {
                        public static void RegisterCustomAppServices(IServiceCollection services)
                        {
                        }
                    }
                    """
            ),
            run.Bytes(Program)
        );
        Assert.Equal(
            handler.Replace("(DataClient dataClient)", "(IDataClient dataClient)", StringComparison.Ordinal),
            run.Text(Handler)
        );
    }

    [Fact]
    public async Task LeavesTheAppsOwnClassOfTheSameName()
    {
        const string source = """
            using Microsoft.Extensions.DependencyInjection;

            namespace MyApp
            {
                public interface IDataClient { }

                public class DataClient : IDataClient { }

                public static class Program
                {
                    public static void RegisterCustomAppServices(IServiceCollection services)
                    {
                        services.AddTransient<IDataClient, DataClient>();
                    }
                }
            }
            """;

        var run = await Upgrade((Program, source));

        AssertUnchanged(run, (Program, source));
        Assert.Empty(Reported(run));
    }

    [Fact]
    public async Task ChangesNothingWithoutTheProject()
    {
        var handler =
            Usings
            + """
                public class Handler(DataClient dataClient)
                {
                    public Task<object> Run(Guid instance) => dataClient.GetFormData(instance, typeof(object));
                }
                """;
        var app = App((Program, ProgramWithBothRegistrations), (Handler, handler));

        var run = await Upgrade(V8App.WithoutProject(app));

        AssertUnchanged(run, (Program, ProgramWithBothRegistrations), (Handler, handler));
        Assert.Contains(At(Handler, 8, "DataClient (implements IDataClient)"), Reported(run));
    }

    [Fact]
    public async Task ChangesNothingInAFileTheProjectDoesNotCompile()
    {
        var handler =
            Usings
            + """
                public class Handler(DataClient dataClient)
                {
                    public Task<object> Run(Guid instance) => dataClient.GetFormData(instance, typeof(object));
                }
                """;
        var project = new CSharpProject(
            _v8.Value.ParseOptions,
            _v8.Value.WithoutCode,
            new HashSet<AppPath> { AppPath.Parse(Handler) }
        );
        var app = App((Program, ProgramWithBothRegistrations), (Handler, handler));

        var run = await Upgrade(Compiled(app, project));

        AssertUnchanged(run, (Program, ProgramWithBothRegistrations), (Handler, handler));
    }

    [Fact]
    public async Task KeepsTheClassWhenRetypingAPublicMethodCreatesACrossFileAmbiguity()
    {
        const string consumer = "App/logic/Consumer.cs";
        var handler =
            Usings
            + """
                public static class HelpersA
                {
                    public static void Handle(DataClient client) { }
                }
                """;
        var consumerCode = """
            using Altinn.App.Core.Internal.Data;
            using static HelpersA;
            using static HelpersB;

            public static class HelpersB
            {
                public static void Handle(IDataClient client) { }
            }

            public static class Consumer
            {
                public static void Call(IDataClient client) => Handle(client);
            }
            """;
        AssertCompilesAgainstV8(_v8.Value, (Handler, handler), (consumer, consumerCode));

        var run = await Upgrade((Handler, handler), (consumer, consumerCode));

        AssertUnchanged(run, (Handler, handler), (consumer, consumerCode));
    }

    private static readonly Lazy<CSharpProject> _v8WithConverters = new(() =>
        TestProject.Referencing(
            ("Altinn.App.Core", Library(v9: false)),
            (
                "TestConverters",
                """
                #nullable enable
                using System;
                using System.Threading.Tasks;
                using Altinn.App.Core.Infrastructure.Clients.Storage;
                using Altinn.App.Core.Internal.Data;

                public sealed class OtherDataClient : IDataClient
                {
                    public Task<object> GetFormData(Guid instanceGuid, Type type) => Task.FromResult(new object());
                    public Task DeleteData(Guid instanceGuid, Guid dataGuid, bool delay = false) => Task.CompletedTask;
                }

                public sealed class DataClientBox
                {
                    public static implicit operator DataClient(DataClientBox box) => new();
                    public static implicit operator OtherDataClient(DataClientBox box) => new();
                }
                """
            )
        )
    );

    private static void AssertCompilesAgainstV8(CSharpProject project, params (string Path, string Code)[] files)
    {
        var token = TestContext.Current.CancellationToken;
        var compilation = project.WithoutCode.AddSyntaxTrees(
            files.Select(file =>
                CSharpSyntaxTree.ParseText(file.Code, project.ParseOptions, file.Path, cancellationToken: token)
            )
        );
        var errors = compilation
            .GetDiagnostics(token)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public async Task KeepsTheClassWhenRetypingAPublicConstructorCreatesACrossFileTargetTypedNewAmbiguity()
    {
        const string consumer = "App/logic/Consumer.cs";
        var handler =
            Usings
            + """
                public class Handler
                {
                    public Handler(DataClient client) { }
                }

                public static class Entry
                {
                    public static void Use(Handler handler) { }
                }
                """;
        // Consumer names neither Handler nor DataClient, only target-typed `new(box)`.
        // DataClientBox converts unambiguously to DataClient, but ambiguously to IDataClient (CS0457).
        const string consumerCode = """
            public static class Consumer
            {
                public static void Call(DataClientBox box) => Entry.Use(new(box));
            }
            """;
        AssertCompilesAgainstV8(_v8WithConverters.Value, (Handler, handler), (consumer, consumerCode));

        var run = await Upgrade(Compiled(App((Handler, handler), (consumer, consumerCode)), _v8WithConverters.Value));

        AssertUnchanged(run, (Handler, handler), (consumer, consumerCode));
    }

    [Fact]
    public async Task KeepsTheClassWhenRetypingAnInterfaceMethodCreatesACrossFileAmbiguity()
    {
        const string consumer = "App/logic/Consumer.cs";
        var handler =
            Usings
            + """
                public interface IWorker
                {
                    void Handle(DataClient client);
                }
                """;
        var consumerCode = """
            using Altinn.App.Core.Internal.Data;

            public interface IOther
            {
                void Handle(IDataClient client);
            }

            public interface ICombined : IWorker, IOther { }

            public static class Consumer
            {
                public static void Call(ICombined combined, IDataClient client) => combined.Handle(client);
            }
            """;
        AssertCompilesAgainstV8(_v8.Value, (Handler, handler), (consumer, consumerCode));

        var run = await Upgrade((Handler, handler), (consumer, consumerCode));

        AssertUnchanged(run, (Handler, handler), (consumer, consumerCode));
    }

    [Fact]
    public async Task KeepsTheClassWhenGlobalUsingAliasHidesACrossFileAmbiguity()
    {
        const string globals = "App/GlobalUsings.cs";
        const string consumer = "App/logic/Consumer.cs";
        const string globalsCode = "global using GlobalTarget = Handler;\n";
        var handler =
            Usings
            + """
                public class Handler
                {
                    public Handler(DataClient client) { }
                }
                """;
        // Consumer names neither Handler nor DataClient, and has no local using alias or target-typed `new(...)`.
        const string consumerCode = """
            public static class Consumer
            {
                public static void Call(DataClientBox box) => _ = new GlobalTarget(box);
            }
            """;
        AssertCompilesAgainstV8(
            _v8WithConverters.Value,
            (globals, globalsCode),
            (Handler, handler),
            (consumer, consumerCode)
        );

        var run = await Upgrade(
            Compiled(App((globals, globalsCode), (Handler, handler), (consumer, consumerCode)), _v8WithConverters.Value)
        );

        AssertUnchanged(run, (globals, globalsCode), (Handler, handler), (consumer, consumerCode));
    }

    [Fact]
    public async Task ReplacesPrivateMembersAndLocalVariablesWithUnrelatedFilesPresent()
    {
        const string unrelated = "App/logic/Unrelated.cs";
        var handler =
            Usings
            + """
                public sealed class Handler
                {
                    private DataClient? _client;

                    private void Load(IServiceProvider services)
                    {
                        DataClient client = services.GetRequiredService<DataClient>();
                        _client = client;
                    }

                    public Task<object> Run(Guid instance, IServiceProvider services)
                    {
                        Load(services);
                        return _client!.GetFormData(instance, typeof(object));
                    }
                }
                """;
        const string unrelatedCode = "public sealed class Unrelated { public int Value => 42; }\n";

        var run = await Upgrade(
            (Program, ProgramWithBothRegistrations),
            (Handler, handler),
            (unrelated, unrelatedCode)
        );

        Assert.Contains("private IDataClient? _client;", run.Text(Handler));
        Assert.Contains("IDataClient client = services.GetRequiredService<IDataClient>();", run.Text(Handler));
        Assert.Equal(unrelatedCode, run.Text(unrelated));
        AssertCompilesAgainstV9(run, Program, Handler, unrelated);
        Assert.Empty(Reported(run));
    }

    [Fact]
    public async Task LeavesDefaultLiteralInUnsupportedContractPosition()
    {
        var handler =
            Usings
            + """
                public static class Handler
                {
                    public static DataClient? Pick(bool flag) => flag switch { _ => default };
                }
                """;

        var run = await Upgrade((Handler, handler));

        AssertUnchanged(run, (Handler, handler));
    }

    [Fact]
    public async Task KeepsTheClassWhenAnInheritedCollectionInitializerWouldBecomeAmbiguous()
    {
        const string consumer = "App/logic/Consumer.cs";
        var handler =
            Usings
            + """
                public class Bag : System.Collections.IEnumerable
                {
                    public void Add(DataClient client) { }
                    public System.Collections.IEnumerator GetEnumerator() => throw new NotImplementedException();
                }

                public class Child : Bag { }
                """;
        const string consumerCode = """
            public static class Consumer
            {
                public static Child Create(DataClientBox box) => new Child { box };
            }
            """;
        AssertCompilesAgainstV8(_v8WithConverters.Value, (Handler, handler), (consumer, consumerCode));

        var run = await Upgrade(Compiled(App((Handler, handler), (consumer, consumerCode)), _v8WithConverters.Value));

        AssertUnchanged(run, (Handler, handler), (consumer, consumerCode));
    }

    [Fact]
    public async Task KeepsTheConcreteTypeInAGenericCallInPrimaryConstructorBaseArguments()
    {
        var handler =
            Usings
            + """
                public static class Generic
                {
                    public static Type Get<T>(T value) => typeof(T);
                }

                public class Root(Type type)
                {
                    public Type Value { get; } = type;
                }

                public class Handler(DataClient client) : Root(Generic.Get(client)) { }
                """;
        AssertCompilesAgainstV8(_v8.Value, (Handler, handler));

        var run = await Upgrade((Handler, handler));

        AssertUnchanged(run, (Handler, handler));
    }
}
