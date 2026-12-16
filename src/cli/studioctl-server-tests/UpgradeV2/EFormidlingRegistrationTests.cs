using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.UpgradeV2;

public sealed class EFormidlingRegistrationTests
{
    private const string Id = "csharp.eFormidlingRegistration";
    private const string Usings = "using Altinn.App.Core.EFormidling.Extensions;\n";

    private static string Library(string members) =>
        $$"""
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;

            namespace Altinn.App.Core.EFormidling.Interface
            {
                public interface IEFormidlingMetadata { }
                public interface IEFormidlingReceivers { }
            }

            namespace Altinn.App.Core.EFormidling.Implementation
            {
                public class DefaultEFormidlingReceivers : Altinn.App.Core.EFormidling.Interface.IEFormidlingReceivers { }
            }

            namespace Altinn.App.Core.EFormidling.Extensions
            {
                using Altinn.App.Core.EFormidling.Interface;

                public static class ServiceCollectionExtensions
                {
                    {{members}}
                }
            }
            """;

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                Library(
                    """
                    public static void AddEFormidlingServices<T>(this IServiceCollection services, IConfiguration config)
                        where T : class, IEFormidlingMetadata { }

                    public static void AddEFormidlingServices2<TM, TR>(this IServiceCollection services, IConfiguration config)
                        where TM : class, IEFormidlingMetadata
                        where TR : class, IEFormidlingReceivers { }
                    """
                )
            )
        )
    );

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                Library(
                    """
                    public static Builder AddEFormidling(this IServiceCollection services) => new();

                    public class Builder
                    {
                        public Builder WithMetadata<T>() where T : IEFormidlingMetadata => this;
                        public Builder WithReceivers<T>() where T : IEFormidlingReceivers => this;
                    }
                    """
                )
            )
        )
    );

    private static Task<UpgradeRun> Upgrade(string program, params (string Path, string Code)[] others) =>
        Upgrade(compiled: false, program, others);

    private static Task<UpgradeRun> Upgrade(bool compiled, string program, params (string Path, string Code)[] others)
    {
        var app = others.Aggregate(
            TestApp.Empty().WithFile("App/Program.cs", program),
            (current, file) => current.WithFile(file.Path, file.Code)
        );
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(
            compiled ? snapshot.Given(V8Project.Value, _v8.Value) : snapshot,
            new EFormidlingRegistration()
        );
    }

    private static void AssertCompilesAgainstV9(UpgradeRun run, params string[] paths)
    {
        var token = TestContext.Current.CancellationToken;
        var errors = UpgradedApp
            .Compile(
                _v9.Value.WithoutCode,
                paths.Select(path => CSharpSyntaxTree.ParseText(run.Text(path), path: path, cancellationToken: token))
            )
            .GetDiagnostics(token)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    private static string Register(string statement) =>
        Usings
        + "\nvoid RegisterCustomAppServices(IServiceCollection services, IConfiguration config)\n{\n    "
        + statement
        + "\n}\n";

    [Theory]
    [InlineData(
        "services.AddEFormidlingServices<EFormidlingMetadata>(config); // eFormidling",
        "services.AddEFormidling().WithMetadata<EFormidlingMetadata>(); // eFormidling"
    )]
    [InlineData(
        "services.AddEFormidlingServices2<EFormidlingMetadata, EFormidlingReceivers>(config);",
        "services.AddEFormidling().WithMetadata<EFormidlingMetadata>().WithReceivers<EFormidlingReceivers>();"
    )]
    [InlineData(
        "services.AddEFormidlingServices<EFormidlingMetadata, EFormidlingReceivers>(config);",
        "services.AddEFormidling().WithMetadata<EFormidlingMetadata>().WithReceivers<EFormidlingReceivers>();"
    )]
    [InlineData(
        "builder.Services.AddEFormidlingServices<App.Logic.Meta, App.Logic.Receivers>(config);",
        "builder.Services.AddEFormidling().WithMetadata<App.Logic.Meta>().WithReceivers<App.Logic.Receivers>();"
    )]
    public async Task RegistersEFormidlingWithTheBuilder(string v8, string v9)
    {
        var run = await Upgrade(Register(v8));

        Assert.Equal(Register(v9), run.Text("App/Program.cs"));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.registration.useBuilder", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal(5, finding.Evidence[0].Line);
    }

    [Fact]
    public async Task LeavesOutTheReceiversOfTheAppLibraryThatV9RegistersItself()
    {
        const string implementation = "using Altinn.App.Core.EFormidling.Implementation;\n";
        var run = await Upgrade(
            implementation
                + Register(
                    "services.AddEFormidlingServices2<EFormidlingMetadata, DefaultEFormidlingReceivers>(config);"
                )
        );

        Assert.Equal(
            implementation + Register("services.AddEFormidling().WithMetadata<EFormidlingMetadata>();"),
            run.Text("App/Program.cs")
        );
    }

    [Fact]
    public async Task KeepsReceiversOfTheAppWithTheNameOfTheLibrarysOwn()
    {
        var run = await Upgrade(
            "using Altinn.App.Core.EFormidling.Implementation;\n"
                + Register(
                    "services.AddEFormidlingServices2<EFormidlingMetadata, DefaultEFormidlingReceivers>(config);"
                ),
            ("App/logic/DefaultEFormidlingReceivers.cs", "class DefaultEFormidlingReceivers { }\n")
        );

        Assert.Contains(".WithReceivers<DefaultEFormidlingReceivers>();", run.Text("App/Program.cs"));
    }

    [Fact]
    public async Task KeepsTheLineBreaksOfTheReceiver()
    {
        var run = await Upgrade(Register("builder\n        .Services\n        .AddEFormidlingServices<Meta>(config);"));

        Assert.Equal(
            Register("builder\n        .Services\n        .AddEFormidling().WithMetadata<Meta>();"),
            run.Text("App/Program.cs")
        );
    }

    [Theory]
    [InlineData("services.AddEFormidlingServices<EFormidlingMetadata>(config);")]
    [InlineData("services.AddEFormidling().WithMetadata<EFormidlingMetadata>();")]
    public async Task LeavesCodeThatDoesNotCallTheAppLibrarysRegistration(string statement)
    {
        var withoutUsing = Register(statement)[Usings.Length..];
        var ownMethod = Register(statement);
        var run = await Upgrade(withoutUsing);
        var own = await Upgrade(
            ownMethod,
            (
                "App/Extensions.cs",
                "static class E { public static void AddEFormidlingServices<T>(this object s, object c) { } }\n"
            )
        );

        Assert.Equal(withoutUsing, run.Text("App/Program.cs"));
        Assert.Equal(ownMethod, own.Text("App/Program.cs"));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty(own.Step(Id).Findings);
    }

    [Theory]
    [InlineData("ServiceCollectionExtensions.AddEFormidlingServices2<Meta, MyReceivers>(services, config);")]
    [InlineData("services?.AddEFormidlingServices<Meta>(config);")]
    [InlineData("services.AddEFormidlingServices<A, B, C>(config);")]
    public async Task LeavesACallOfAnotherShapeToAPerson(string statement)
    {
        var run = await Upgrade(Register(statement));

        Assert.Equal(Register(statement), run.Text("App/Program.cs"));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.registration.unexpectedCall", FindingKind.Manual), (finding.Code, finding.Kind));
    }

    [Fact]
    public async Task WarnsWhenTheConfigurationWasNotAPlainVariable()
    {
        var run = await Upgrade(Register("services.AddEFormidlingServices<Meta>(new ConfigurationBuilder().Build());"));

        Assert.Equal(Register("services.AddEFormidling().WithMetadata<Meta>();"), run.Text("App/Program.cs"));
        Assert.Equal(
            [
                ("csharp.rewrite.registration.useBuilder", FindingKind.Changed),
                ("csharp.rewrite.registration.reviewConfiguration", FindingKind.Warning),
            ],
            run.Step(Id).Findings.Select(finding => (finding.Code, finding.Kind))
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RewritesTheLibraryCallInsideAWrapperOfTheSameName(bool compiled)
    {
        const string code = """
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using Altinn.App.Core.EFormidling.Extensions;
            using Altinn.App.Core.EFormidling.Interface;

            public class App
            {
                public void AddEFormidlingServices<T>(IServiceCollection services, IConfiguration config)
                    where T : class, IEFormidlingMetadata =>
                    services.AddEFormidlingServices<T>(config);
            }
            """;

        var run = await Upgrade(compiled, code);

        Assert.Contains(
            "services.AddEFormidling().WithMetadata<T>();",
            run.Text("App/Program.cs"),
            StringComparison.Ordinal
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.registration.useBuilder", FindingKind.Changed), (finding.Code, finding.Kind));
        AssertCompilesAgainstV9(run, "App/Program.cs");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RewritesACallImportedThroughUsingStatic(bool compiled)
    {
        const string code = """
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using static Altinn.App.Core.EFormidling.Extensions.ServiceCollectionExtensions;
            using Altinn.App.Core.EFormidling.Interface;

            public class App
            {
                public void Register<T>(IServiceCollection services, IConfiguration config)
                    where T : class, IEFormidlingMetadata =>
                    services.AddEFormidlingServices<T>(config);
            }
            """;

        var run = await Upgrade(compiled, code);

        Assert.Contains(
            "services.AddEFormidling().WithMetadata<T>();",
            run.Text("App/Program.cs"),
            StringComparison.Ordinal
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.registration.useBuilder", FindingKind.Changed), (finding.Code, finding.Kind));
        AssertCompilesAgainstV9(run, "App/Program.cs");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAppsOwnExtensionMethodDoesNotStopOtherRegistrations(bool compiled)
    {
        const string program = """
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using Altinn.App.Core.EFormidling.Extensions;
            using Altinn.App.Core.EFormidling.Interface;

            public class Meta : IEFormidlingMetadata { }
            public class Recv : IEFormidlingReceivers { }

            public class App
            {
                public void Register(IServiceCollection services, IConfiguration config, object custom)
                {
                    custom.AddEFormidlingServices<Meta>(config);
                    services.AddEFormidlingServices2<Meta, Recv>(config);
                }
            }
            """;
        const string own = """
            public static class OwnExtensions
            {
                public static void AddEFormidlingServices<T>(this object target, object config) { }
            }
            """;

        var run = await Upgrade(compiled, program, ("App/Extensions.cs", own));

        Assert.Contains(
            "custom.AddEFormidlingServices<Meta>(config);",
            run.Text("App/Program.cs"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "services.AddEFormidling().WithMetadata<Meta>().WithReceivers<Recv>();",
            run.Text("App/Program.cs"),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstV9(run, "App/Program.cs", "App/Extensions.cs");
    }
}
