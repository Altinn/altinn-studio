using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class UnusedPdfFormattersTests
{
    private const string Id = "csharp.removeUnusedPdfFormatters";
    private const string FormatterPath = "App/logic/Pdf/PdfFormatter.cs";
    private const string ServicesPath = "App/Services.cs";

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Models
                {
                    public class LayoutSettings { }
                }

                namespace Altinn.App.Core.Features
                {
                    public interface IPdfFormatter
                    {
                        System.Threading.Tasks.Task<Altinn.App.Core.Models.LayoutSettings> FormatPdf(
                            Altinn.App.Core.Models.LayoutSettings layoutSettings,
                            object data
                        );
                    }
                }
                """
            )
        )
    );

    private const string PassThrough =
        "public Task<LayoutSettings> FormatPdf(LayoutSettings layoutSettings, object data) => Task.FromResult(layoutSettings);";

    private const string WithLogic =
        "public Task<LayoutSettings> FormatPdf(LayoutSettings layoutSettings, object data) => "
        + "Task.FromResult(data is string ? new LayoutSettings() : layoutSettings);";

    private static string Formatter(string members, string besides = "") =>
        $$"""
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models;

            namespace Altinn.App.AppLogic.Print
            {
                {{besides}}
                public class PdfHandler : IPdfFormatter
                {
                    {{members}}
                }
            }
            """;

    private const string Registration = """
        using Altinn.App.AppLogic.Print;
        using Altinn.App.Core.Features;
        using Microsoft.Extensions.DependencyInjection;

        namespace Altinn.App
        {
            public static class Services
            {
                public static void Register(IServiceCollection services)
                {
                    // Register your apps custom service implementations here.
                    services.AddTransient<IPdfFormatter, PdfHandler>();
                    services.AddTransient<object, object>();
                }
            }
        }
        """;

    private const string RegistrationRemoved = """
        using Altinn.App.Core.Features;
        using Microsoft.Extensions.DependencyInjection;

        namespace Altinn.App
        {
            public static class Services
            {
                public static void Register(IServiceCollection services)
                {
                    // Register your apps custom service implementations here.
                    services.AddTransient<object, object>();
                }
            }
        }
        """;

    private static Task<UpgradeRun> Run(TestApp app, bool compiled = true)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(
            compiled ? snapshot.Given(V8Project.Value, _v8.Value) : snapshot,
            new UnusedPdfFormatters()
        );
    }

    [Theory]
    [InlineData(PassThrough)]
    [InlineData("public Task<LayoutSettings> FormatPdf(LayoutSettings s, object data) { return Task.FromResult(s); }")]
    [InlineData(
        "public async Task<LayoutSettings> FormatPdf(LayoutSettings s, object data) => await Task.FromResult(s);"
    )]
    [InlineData("public async Task<LayoutSettings> FormatPdf(LayoutSettings s, object data) { return s; }")]
    public async Task DeletesAFormatterThatReturnsTheSettingsUnchangedWithItsRegistrationAndImport(string formatPdf)
    {
        var app = TestApp.Empty().WithFile(FormatterPath, Formatter(formatPdf)).WithFile(ServicesPath, Registration);

        var run = await Run(app);

        Assert.Null(run.Result.Find(AppPath.Parse(FormatterPath)));
        Assert.Equal(RegistrationRemoved, run.Text(ServicesPath));
        var step = run.Step(Id);
        var finding = Assert.Single(step.Findings);
        Assert.Equal("csharp.rewrite.removeUnusedFormatter", finding.Code);
        Assert.Equal(FindingKind.Changed, finding.Kind);
        Assert.Contains("returned the layout settings unchanged", finding.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(FormatterPath), 0, "PdfHandler"),
                new Evidence(AppPath.Parse(ServicesPath), 12, "PdfHandler"),
            ],
            finding.Evidence
        );
    }

    [Fact]
    public async Task DeletesAFormatterWithLogicThatIsNeverRegistered()
    {
        var run = await Run(TestApp.Empty().WithFile(FormatterPath, Formatter(WithLogic)));

        Assert.Null(run.Result.Find(AppPath.Parse(FormatterPath)));
        Assert.Contains("never registered", Assert.Single(run.Step(Id).Findings).Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string> KeptFormatters =>
        new()
        {
            // Registered, with logic
            { Formatter(WithLogic), ServicesPath, Registration },
            // Registered, with a constructor that could do something
            { Formatter("public PdfHandler() { }\n" + PassThrough), ServicesPath, Registration },
            // Sharing its file
            { Formatter(PassThrough, besides: "public delegate void Formatted();"), ServicesPath, Registration },
            // Referred to elsewhere
            {
                Formatter(PassThrough),
                "App/logic/Wrapper.cs",
                "namespace Altinn.App.AppLogic.Print { public class Wrapper { private readonly PdfHandler _inner = new(); } }"
            },
            // In an app with code a preprocessor condition leaves out
            {
                Formatter(PassThrough),
                ServicesPath,
                Registration.Replace(
                    "        services.AddTransient<IPdfFormatter, PdfHandler>();",
                    "#if RELEASE\n        services.AddTransient<IPdfFormatter, PdfHandler>();\n#endif",
                    StringComparison.Ordinal
                )
            },
        };

    [Theory]
    [MemberData(nameof(KeptFormatters))]
    public async Task KeepsTheFormatter(string formatter, string otherPath, string other)
    {
        var app = TestApp.Empty().WithFile(FormatterPath, formatter).WithFile(otherPath, other);

        var run = await Run(app);

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(formatter, run.Text(FormatterPath));
        Assert.Equal(other, run.Text(otherPath));
    }

    [Fact]
    public async Task KeepsTheImportWhenTheNamespaceHasOtherTypes()
    {
        var app = TestApp
            .Empty()
            .WithFile(FormatterPath, Formatter(PassThrough))
            .WithFile("App/logic/Pdf/Footer.cs", "namespace Altinn.App.AppLogic.Print { public class Footer { } }")
            .WithFile(ServicesPath, Registration);

        var run = await Run(app);

        Assert.Equal("using Altinn.App.AppLogic.Print;\n" + RegistrationRemoved, run.Text(ServicesPath));
    }

    [Fact]
    public async Task KeepsAFormatterOfTheAppsOwnInterface()
    {
        var formatter = Formatter(PassThrough)
            .Replace("using Altinn.App.Core.Features;\n", "", StringComparison.Ordinal)
            .Replace(
                "    public class PdfHandler",
                "    public interface IPdfFormatter { }\n    public class PdfHandler",
                StringComparison.Ordinal
            );

        var run = await Run(TestApp.Empty().WithFile(FormatterPath, formatter));

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(formatter, run.Text(FormatterPath));
    }

    [Fact]
    public async Task WithoutTheProjectChangesNothing()
    {
        var app = TestApp.Empty().WithFile(FormatterPath, Formatter(PassThrough)).WithFile(ServicesPath, Registration);

        var run = await Run(app, compiled: false);

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(Formatter(PassThrough), run.Text(FormatterPath));
        Assert.Equal(Registration, run.Text(ServicesPath));
    }

    [Fact]
    public async Task KeepsTheFormatterWhenReferencedFromAUtf16File()
    {
        var utf16 = System
            .Text.Encoding.Unicode.GetPreamble()
            .Concat(
                System.Text.Encoding.Unicode.GetBytes(
                    "namespace Altinn.App.AppLogic.Print { public class Wrapper { private readonly PdfHandler _inner = new(); } }"
                )
            )
            .ToArray();
        var app = TestApp
            .Empty()
            .WithFile(FormatterPath, Formatter(PassThrough))
            .WithFile("App/logic/Wrapper.cs", utf16);

        var run = await Run(app);

        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal(Formatter(PassThrough), run.Text(FormatterPath));
    }
}
