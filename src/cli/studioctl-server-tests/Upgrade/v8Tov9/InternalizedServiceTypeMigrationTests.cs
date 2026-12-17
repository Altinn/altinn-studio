using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Covers the rewrite of the service classes that are internal in v9. The contract is that a class is either gone
/// from the app afterwards, with the result compiling against a v9-shaped stub, or left exactly as it was for
/// <see cref="InternalizedServiceTypeDetector"/> to report.
/// </summary>
public sealed class InternalizedServiceTypeMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    private string Write(string relativePath, string content) =>
        _app.Write(relativePath, content.ReplaceLineEndings("\n"));

    /// <summary>
    /// The service surface with the classes public, as in v8, or internal, as in v9.
    /// </summary>
    private static string SdkStub(bool v9)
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

    private static readonly Lazy<MetadataReference> _v8Sdk = new(static () =>
        SemanticScannerFactory.EmitStubAssembly("Altinn.App.Core", SdkStub(v9: false))
    );

    private static readonly Lazy<MetadataReference> _v9Sdk = new(static () =>
        SemanticScannerFactory.EmitStubAssembly("Altinn.App.Core", SdkStub(v9: true))
    );

    private CSharpSourceScanner Scanner() => SemanticScannerFactory.CreateScanner(AppFolder, _v8Sdk.Value);

    private MigrationResult Migrate(CSharpSourceScanner? scanner = null) =>
        (scanner ?? Scanner()).RunAndApply(static s =>
            new InternalizedServiceTypeMigration(s).Migrate(TestContext.Current.CancellationToken)
        );

    private void AssertCompilesAgainstV9() =>
        Assert.Empty(SemanticScannerFactory.CompileErrors(AppFolder, _v9Sdk.Value));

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

    [Fact]
    public void RegistrationOfTheClassForItsInterface_IsRemoved()
    {
        Write(
            "Program.cs",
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
        );

        var result = Migrate();

        var program = _app.Read("Program.cs");
        Assert.DoesNotContain("DataClient>", program);
        Assert.DoesNotContain("PdfService>", program);
        Assert.DoesNotContain("AppResourcesSI", program);
        AssertCompilesAgainstV9();
        Assert.Contains(
            result.Warnings,
            static w => w.Contains("Program.cs:12: services.AddTransient<IDataClient, DataClient>()")
        );
        Assert.False(result.RequiresManualFollowUp);
    }

    [Theory]
    [InlineData("services.AddSingleton<IPdfService, PdfService>();")]
    [InlineData("services.AddSingleton<DataClient>();")]
    [InlineData("services.AddScoped<IDataClient, DataClient>();")]
    [InlineData(
        "services.AddTransient<Altinn.App.Core.Internal.App.IAppResources, Altinn.App.Core.Implementation.AppResourcesSI>();"
    )]
    public void RegistrationWithAnotherLifetimeThanTheLibrarys_IsLeftAlone(string registration)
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
        Write("Program.cs", source);
        var scanner = Scanner();

        var result = Migrate(scanner);

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
        var reported = new InternalizedServiceTypeDetector(scanner.PristineView, liveView: scanner).Detect();
        Assert.True(reported.RequiresManualFollowUp);
    }

    [Fact]
    public void ProfileClient_IsLeftAlone()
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
        Write("Program.cs", source);
        var scanner = Scanner();

        var result = Migrate(scanner);

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
        var reported = new InternalizedServiceTypeDetector(scanner.PristineView, liveView: scanner).Detect();
        Assert.True(reported.RequiresManualFollowUp);
        Assert.Contains(reported.Warnings, static w => w.Contains("ProfileClient (implements IProfileClient, which"));
    }

    [Fact]
    public void ClassUsedOnlyAsItsInterface_IsReplacedEverywhere()
    {
        Write("Program.cs", ProgramWithBothRegistrations);
        Write(
            "logic/Handler.cs",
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
        );
        var scanner = Scanner();

        var result = Migrate(scanner);

        var handler = _app.Read("logic/Handler.cs");
        Assert.Contains("private readonly global::Altinn.App.Core.Internal.Data.IDataClient _dataClient;", handler);
        Assert.Contains("private readonly global::Altinn.App.Core.Internal.Pdf.IPdfService? _pdf;", handler);
        Assert.Contains("services.GetRequiredService<global::Altinn.App.Core.Internal.Pdf.IPdfService>()", handler);
        Assert.Contains("services.GetService<global::Altinn.App.Core.Internal.Data.IDataClient>()", handler);
        var program = _app.Read("Program.cs");
        Assert.Contains("services.AddTransient<Handler>();", program);
        Assert.DoesNotContain("DataClient", program);
        AssertCompilesAgainstV9();
        Assert.Contains(result.Warnings, static w => w.Contains("Handler.cs:10: DataClient -> IDataClient"));
        // The comment above the registration is not part of what the report quotes.
        Assert.Contains(
            result.Warnings,
            static w => w.EndsWith(": services.AddTransient<IDataClient, DataClient>()", StringComparison.Ordinal)
        );

        // Nothing of the class is left to report.
        var reported = new InternalizedServiceTypeDetector(scanner.PristineView, liveView: scanner).Detect();
        Assert.Empty(reported.Findings);
    }

    [Theory]
    [InlineData("_dataClient.Flush();", "a member the interface does not have")]
    [InlineData("await _dataClient.DeleteData(instance, instance);", "a default the interface does not share")]
    [InlineData("var other = new DataClient();", "a class the app constructs")]
    [InlineData("Register(_dataClient);", "a type parameter inferred from the class")]
    [InlineData("object boxed = (DataClient)_dataClient;", "a cast to the class")]
    [InlineData("Func<DataClient> same = () => _dataClient;", "a use the rule does not know")]
    public async Task ClassUsedAsMoreThanItsInterface_IsLeftAlone(string statement, string reason)
    {
        Write("Program.cs", ProgramWithBothRegistrations);
        var handler = Write(
            "logic/Handler.cs",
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
                """
        );
        var before = await File.ReadAllTextAsync(handler, TestContext.Current.CancellationToken);
        var scanner = Scanner();

        var result = Migrate(scanner);

        Assert.True(result.Findings.Count == 0, reason);
        Assert.Equal(before, _app.Read("logic/Handler.cs"));
        Assert.Equal(ProgramWithBothRegistrations.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
        var reported = new InternalizedServiceTypeDetector(scanner.PristineView, liveView: scanner).Detect();
        Assert.Contains(
            reported.Warnings,
            static w => w.Contains("Program.cs:15: DataClient (implements IDataClient)")
        );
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
    public void MethodWithOverloadsThatTakesTheClass_KeepsTheClass(string members)
    {
        // With the interface in place of the class, a call can pick another overload without an error.
        Write("Program.cs", ProgramWithBothRegistrations);
        var source =
            Usings
            + $$"""
                public class Handler
                {
                    private readonly DataClient _dataClient;

                    public Handler(DataClient dataClient) => _dataClient = dataClient;

                {{members}}
                }
                """;
        Write("logic/Handler.cs", source);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("logic/Handler.cs"));
    }

    [Fact]
    public void OptionalLookupOfAClassTheAppDoesNotRegister_IsLeftAlone()
    {
        // The lookup finds nothing in v8, and would find the libraries' registration as the interface.
        var source =
            Usings
            + """
                public class Handler(IServiceProvider services)
                {
                    public bool Enabled => services.GetService<DataClient>() is not null;
                }
                """;
        Write("logic/Handler.cs", source);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("logic/Handler.cs"));
    }

    [Fact]
    public void AppThatWrapsTheClass_IsLeftAlone()
    {
        // With the parameter retyped, the wrapper would be handed itself.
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
        Write("Program.cs", source);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
    }

    [Theory]
    [InlineData("services.AddTransient<IDataClient>(_ => null!);")]
    [InlineData("services.AddTransient(typeof(IDataClient), typeof(object));")]
    [InlineData("System.Collections.Generic.IEnumerable<IDataClient>? every = null;")]
    public void RegistrationBesideAnotherForTheInterface_IsLeftAlone(string other)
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
        Write("Program.cs", source);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
    }

    [Fact]
    public void InterfaceUnderAnotherName_KeepsTheClass()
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
        Write("Program.cs", source);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
    }

    /// <summary>
    /// The app compiled as the given kind of output, with files it links in from outside its folder.
    /// </summary>
    private CSharpCompilation CompileApp(OutputKind kind, params SyntaxTree[] linked)
    {
        var trees = Directory
            .EnumerateFiles(AppFolder, "*.cs", SearchOption.AllDirectories)
            .Select(static path =>
                CSharpSyntaxTree.ParseText(
                    File.ReadAllText(path),
                    path: path,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            );
        var compilation = CSharpCompilation.Create(
            "Altinn.Application",
            trees.Concat(linked),
            SemanticScannerFactory.RuntimeReferences.Append(_v8Sdk.Value),
            new CSharpCompilationOptions(kind)
        );
        Assert.DoesNotContain(
            compilation.GetDiagnostics(TestContext.Current.CancellationToken),
            static d => d.Severity == DiagnosticSeverity.Error
        );
        return compilation;
    }

    [Fact]
    public void RegistrationAmongTopLevelStatements_IsRemoved()
    {
        Write(
            "Program.cs",
            Usings
                + """
                var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);
                builder.Services.AddTransient<IDataClient, DataClient>();
                Console.WriteLine(builder.Services.Count);
                """
        );
        // Top-level statements need an executable, which the shared factory does not build.
        var compilation = CompileApp(OutputKind.ConsoleApplication);

        Migrate(new CSharpSourceScanner(AppFolder, compilation));

        Assert.Equal(
            (
                Usings
                + """
                var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);
                Console.WriteLine(builder.Services.Count);
                """
            ).ReplaceLineEndings("\n"),
            _app.Read("Program.cs")
        );
    }

    [Theory]
    [InlineData("public class Shared(DataClient dataClient) { public DataClient Client => dataClient; }")]
    [InlineData("#if LEGACY\npublic class Shared(DataClient dataClient) { }\n#endif")]
    [InlineData(
        "public static class Shared { public static void Clear(IServiceCollection services) => services.RemoveAll<IDataClient>(); }"
    )]
    public void FileOutsideTheAppFolderThatTheRewriteDependsOn_KeepsTheClass(string shared)
    {
        // The app compiles the linked file, but the upgrade cannot rewrite it.
        Write("Program.cs", ProgramWithBothRegistrations);
        Write("logic/Handler.cs", "public class Handler { }");
        var linked = CSharpSyntaxTree.ParseText(
            Usings + shared,
            path: Path.Combine(_app.Root, "Shared", "Shared.cs"),
            cancellationToken: TestContext.Current.CancellationToken
        );
        var compilation = CompileApp(OutputKind.DynamicallyLinkedLibrary, linked);

        var result = Migrate(new CSharpSourceScanner(AppFolder, compilation));

        Assert.Empty(result.Findings);
        Assert.Equal(ProgramWithBothRegistrations.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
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
    public void RegistrationThatDoesMoreThanRepeatTheLibrary_IsLeftAlone(string registration)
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
        Write("Program.cs", source);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
    }

    [Fact]
    public void FileTheScannerCannotEdit_KeepsTheClassEverywhere()
    {
        // The comment is not ASCII, and it would go with the registration it follows.
        var program = _app.WriteBytes(
            "Program.cs",
            System.Text.Encoding.Latin1.GetBytes(
                (
                    Usings
                    + """
                    public static class Program
                    {
                        public static void RegisterCustomAppServices(IServiceCollection services)
                        {
                            services.AddTransient<DataClient>(); // Dataklienten vår
                        }
                    }
                    """
                ).ReplaceLineEndings("\n")
            )
        );
        var programBefore = File.ReadAllBytes(program);
        var handler =
            Usings
            + """
                public class Handler(DataClient dataClient)
                {
                    public Task<object> Run(Guid instance) => dataClient.GetFormData(instance, typeof(object));
                }
                """;
        Write("logic/Handler.cs", handler);

        var result = Migrate();

        Assert.Equal("v9.csharp.encoding", Assert.Single(result.Findings).Code);
        Assert.Equal(programBefore, File.ReadAllBytes(program));
        Assert.Equal(handler.ReplaceLineEndings("\n"), _app.Read("logic/Handler.cs"));
    }

    [Fact]
    public void AppsOwnClassOfTheSameName_IsLeftAlone()
    {
        var source = """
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
        Write("Program.cs", source);

        var result = Migrate();

        Assert.Empty(result.Findings);
        Assert.Equal(source.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
    }

    [Fact]
    public void WithoutTheV8Compilation_NothingIsRewritten()
    {
        Write("Program.cs", ProgramWithBothRegistrations);
        Write("logic/Handler.cs", "public class Handler { }");

        var result = Migrate(new CSharpSourceScanner(AppFolder));

        Assert.Empty(result.Findings);
        Assert.Equal(ProgramWithBothRegistrations.ReplaceLineEndings("\n"), _app.Read("Program.cs"));
    }
}
