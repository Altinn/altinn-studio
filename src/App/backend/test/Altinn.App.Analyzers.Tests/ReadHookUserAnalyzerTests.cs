using Altinn.App.Analyzers.Tests.Fixtures;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Altinn.App.Analyzers.Tests;

public class ReadHookUserAnalyzerTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features;
        using Altinn.App.Core.Features.Auth;
        using Altinn.App.Core.Features.DataProcessing;
        using Altinn.App.Core.Helpers;
        using Altinn.App.Core.Models;
        using Altinn.Platform.Storage.Interface.Models;
        using Microsoft.AspNetCore.Http;

        """;

    [Fact]
    public async Task Reports_GetUserContext_In_ProcessDataRead()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Processor(UserHelper userHelper, IHttpContextAccessor accessor) : IDataProcessor
                {
                    public async Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language)
                    {
                        var context = await userHelper.GetUserContext(accessor.HttpContext!);
                    }

                    public Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language) =>
                        Task.CompletedTask;
                }
                """
        );

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(Diagnostics.Authorization.ReadHookRequiresUser.Id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("'Processor.ProcessDataRead' calls UserHelper.GetUserContext", diagnostic.GetMessage());
    }

    [Fact]
    public async Task Reports_A_Cast_To_User_In_Options_Providers_And_Generic_Processors()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Options(IAuthenticationContext auth) : IAppOptionsProvider
                {
                    public string Id => "options";

                    public Task<AppOptions> GetAppOptions(string? language, Dictionary<string, string> keyValuePairs)
                    {
                        var user = (Authenticated.User)auth.Current;
                        return Task.FromResult(new AppOptions());
                    }
                }

                public sealed class InstanceOptions(IAuthenticationContext auth) : IInstanceAppOptionsProvider
                {
                    public string Id => "instanceOptions";

                    public Task<AppOptions> GetInstanceAppOptions(
                        InstanceIdentifier instanceIdentifier,
                        string? language,
                        Dictionary<string, string> keyValuePairs
                    )
                    {
                        Func<Authenticated.User> load = () => (Authenticated.User)auth.Current;
                        return Task.FromResult(new AppOptions());
                    }
                }

                public sealed class Model { }

                public sealed class Processor(IAuthenticationContext auth) : GenericDataProcessor<Model>
                {
                    public override Task ProcessDataRead(Instance instance, Guid? dataId, Model model, string? language)
                    {
                        Authenticated.User Current() => (Authenticated.User)auth.Current;
                        return Task.CompletedTask;
                    }

                    public override Task ProcessDataWrite(Instance instance, Guid? dataId, Model model, Model? previousModel, string? language) =>
                        Task.CompletedTask;
                }
                """
        );

        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal(Diagnostics.Authorization.ReadHookRequiresUser.Id, d.Id));
        Assert.Contains("'Options.GetAppOptions' casts the caller", diagnostics[0].GetMessage());
        Assert.Contains("'InstanceOptions.GetInstanceAppOptions'", diagnostics[1].GetMessage());
        Assert.Contains("'Processor.ProcessDataRead'", diagnostics[2].GetMessage());
    }

    [Fact]
    public async Task Allows_Checking_The_Caller_And_Other_Methods()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Processor(UserHelper userHelper, IAuthenticationContext auth, IHttpContextAccessor accessor)
                    : IDataProcessor
                {
                    public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language)
                    {
                        if (auth.Current is Authenticated.User user) { }
                        var maybe = auth.Current as Authenticated.User;
                        return Task.CompletedTask;
                    }

                    public async Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language)
                    {
                        var context = await userHelper.GetUserContext(accessor.HttpContext!);
                        var user = (Authenticated.User)auth.Current;
                    }
                }
                """
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Reports_Overrides_Of_Hooks_In_The_Apps_Own_Base_Classes()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public class BaseProcessor : IDataProcessor
                {
                    public virtual Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language) =>
                        Task.CompletedTask;

                    public Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language) =>
                        Task.CompletedTask;
                }

                public sealed class Processor(IAuthenticationContext auth) : BaseProcessor
                {
                    public override Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language)
                    {
                        var user = (Authenticated.User)auth.Current;
                        return Task.CompletedTask;
                    }
                }

                public abstract class BaseOptions : IAppOptionsProvider
                {
                    public string Id => "options";

                    public abstract Task<AppOptions> GetAppOptions(string? language, Dictionary<string, string> keyValuePairs);
                }

                public sealed class Options(IAuthenticationContext auth) : BaseOptions
                {
                    public override Task<AppOptions> GetAppOptions(string? language, Dictionary<string, string> keyValuePairs)
                    {
                        var user = (Authenticated.User)auth.Current;
                        return Task.FromResult(new AppOptions());
                    }
                }
                """
        );

        Assert.Equal(2, diagnostics.Count);
        Assert.Contains("'Processor.ProcessDataRead'", diagnostics[0].GetMessage());
        Assert.Contains("'Options.GetAppOptions'", diagnostics[1].GetMessage());
    }

    [Fact]
    public async Task Projects_That_Are_Not_Apps_Are_Not_Analyzed()
    {
        var diagnostics = await Analyze(
            Usings
                + """
                public sealed class Processor(IAuthenticationContext auth) : IDataProcessor
                {
                    public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language)
                    {
                        var user = (Authenticated.User)auth.Current;
                        return Task.CompletedTask;
                    }

                    public Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language) =>
                        Task.CompletedTask;
                }
                """,
            isAltinnApp: false
        );

        Assert.Empty(diagnostics);
    }

    private static async Task<IReadOnlyList<Diagnostic>> Analyze(string source, bool isAltinnApp = true)
    {
        // Load the assemblies the snippets use, so they are among the references.
        _ = typeof(Altinn.App.Core.Helpers.UserHelper).Assembly;
        _ = typeof(Altinn.Platform.Storage.Interface.Models.Instance).Assembly;
        _ = typeof(Microsoft.AspNetCore.Http.HttpContext).Assembly;
        _ = typeof(Microsoft.AspNetCore.Http.IHttpContextAccessor).Assembly;

        var references = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location));

        var compilation = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText(source, path: "/repo/App/Processor.cs")],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var options = new AnalyzerOptions([], new AltinnAppOptionsProvider(isAltinnApp));
        var diagnostics = await compilation
            .WithAnalyzers([new ReadHookUserAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None);

        return diagnostics.OrderBy(d => d.Location.GetLineSpan().StartLinePosition).ToList();
    }
}
