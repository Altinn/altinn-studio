using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class UnusedPdfFormatterMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    private static MigrationResult Migrate(CSharpSourceScanner scanner) =>
        scanner.RunAndApply(source => new UnusedPdfFormatterMigration(source).Migrate());

    private CSharpSourceScanner Scanner() => SemanticScannerFactory.CreateScanner(AppFolder, _coreStub.Value);

    private static readonly Lazy<MetadataReference> _coreStub = new(static () =>
        SemanticScannerFactory.EmitStubAssembly(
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
    );

    private const string PassThrough =
        "public Task<LayoutSettings> FormatPdf(LayoutSettings layoutSettings, object data) => Task.FromResult(layoutSettings);";

    private const string WithLogic =
        "public Task<LayoutSettings> FormatPdf(LayoutSettings layoutSettings, object data) => "
        + "Task.FromResult(data is string ? new LayoutSettings() : layoutSettings);";

    /// <summary>A formatter file with <paramref name="members"/>, and <paramref name="besides"/> declared next to it.</summary>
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

    [Theory]
    [InlineData(PassThrough)]
    [InlineData("public Task<LayoutSettings> FormatPdf(LayoutSettings s, object data) { return Task.FromResult(s); }")]
    [InlineData(
        "public async Task<LayoutSettings> FormatPdf(LayoutSettings s, object data) => await Task.FromResult(s);"
    )]
    [InlineData("public async Task<LayoutSettings> FormatPdf(LayoutSettings s, object data) { return s; }")]
    public void DeletesAFormatterThatReturnsTheSettingsUnchanged_WithItsRegistrationAndImport(string formatPdf)
    {
        var formatter = _app.Write("logic/Pdf/PdfFormatter.cs", Formatter(formatPdf));
        var services = _app.Write("Services.cs", Registration);
        var scanner = Scanner();

        var result = Migrate(scanner);

        Assert.False(File.Exists(formatter));
        Assert.Equal(RegistrationRemoved, File.ReadAllText(services));
        Assert.Contains("returned the layout settings unchanged", Assert.Single(result.Messages).Text);
        Assert.Empty(new RemovedPdfFormatterDetector(scanner).Detect().Messages);
        Assert.DoesNotContain(scanner.PristineView.Files, file => file.RelativePath == "logic/Pdf/PdfFormatter.cs");
    }

    [Fact]
    public void DeletesAFormatterWithLogic_ThatIsNeverRegistered()
    {
        var formatter = _app.Write("logic/Pdf/PdfFormatter.cs", Formatter(WithLogic));

        var result = Migrate(Scanner());

        Assert.False(File.Exists(formatter));
        Assert.Contains("never registered", Assert.Single(result.Messages).Text);
    }

    public static TheoryData<string, string, string> KeptFormatters =>
        new()
        {
            // Registered, with logic
            { Formatter(WithLogic), "Services.cs", Registration },
            // Registered, with a constructor that could have an effect
            { Formatter("public PdfHandler() { }\n" + PassThrough), "Services.cs", Registration },
            // Sharing its file
            { Formatter(PassThrough, besides: "public delegate void Formatted();"), "Services.cs", Registration },
            // Referred to elsewhere
            {
                Formatter(PassThrough),
                "logic/Wrapper.cs",
                "namespace Altinn.App.AppLogic.Print { public class Wrapper { private readonly PdfHandler _inner = new(); } }"
            },
            // In an app with code excluded by a preprocessor condition
            {
                Formatter(PassThrough),
                "Services.cs",
                Registration.Replace(
                    "        services.AddTransient<IPdfFormatter, PdfHandler>();",
                    "#if RELEASE\n        services.AddTransient<IPdfFormatter, PdfHandler>();\n#endif",
                    StringComparison.Ordinal
                )
            },
        };

    [Theory]
    [MemberData(nameof(KeptFormatters))]
    public void KeepsTheFormatter(string formatterSource, string otherPath, string otherSource)
    {
        var formatter = _app.Write("logic/Pdf/PdfFormatter.cs", formatterSource);
        _app.Write(otherPath, otherSource);

        var result = Migrate(Scanner());

        Assert.Empty(result.Messages);
        Assert.Equal(formatterSource, File.ReadAllText(formatter));
    }

    [Fact]
    public void KeepsTheImport_WhenTheNamespaceHasOtherTypes()
    {
        _app.Write("logic/Pdf/PdfFormatter.cs", Formatter(PassThrough));
        _app.Write("logic/Pdf/Footer.cs", "namespace Altinn.App.AppLogic.Print { public class Footer { } }");
        var services = _app.Write("Services.cs", Registration);

        Migrate(Scanner());

        Assert.Equal("using Altinn.App.AppLogic.Print;\n" + RegistrationRemoved, File.ReadAllText(services));
    }

    [Fact]
    public void WithoutSemanticModels_ChangesNothing()
    {
        var formatter = _app.Write("logic/Pdf/PdfFormatter.cs", Formatter(PassThrough));

        var result = Migrate(_app.Scan());

        Assert.Empty(result.Messages);
        Assert.True(File.Exists(formatter));
    }

    [Fact]
    public void KeepsTheFormatter_WhenAnotherCSharpFileHasUnsupportedEncoding()
    {
        var formatter = _app.Write("logic/Pdf/PdfFormatter.cs", Formatter(PassThrough));
        var utf16 = System
            .Text.Encoding.Unicode.GetPreamble()
            .Concat(
                System.Text.Encoding.Unicode.GetBytes(
                    "namespace Altinn.App.AppLogic.Print { public class Wrapper { private readonly PdfHandler _inner = new(); } }"
                )
            )
            .ToArray();
        _app.WriteBytes("logic/Wrapper.cs", utf16);

        var result = Migrate(Scanner());

        Assert.Empty(result.Messages);
        Assert.True(File.Exists(formatter));
    }

    [Fact]
    public void KeepsTheFormatter_WhenLatin1RegistrationLineContainsNonAsciiComment()
    {
        var formatter = _app.Write("logic/Pdf/PdfFormatter.cs", Formatter(PassThrough));
        var latin1Source = Registration.Replace(
            "services.AddTransient<IPdfFormatter, PdfHandler>();",
            "services.AddTransient<IPdfFormatter, PdfHandler>(); // Før",
            StringComparison.Ordinal
        );
        var latin1Bytes = System.Text.Encoding.Latin1.GetBytes(latin1Source);
        var services = _app.WriteBytes("Services.cs", latin1Bytes);

        var scanner = Scanner();
        var result = scanner.Complete(new UnusedPdfFormatterMigration(scanner).Migrate());
        UpgradeWorkspace.ApplyDirect(scanner.App.Root, result.Edits);

        Assert.True(File.Exists(formatter));
        Assert.Equal(latin1Bytes, File.ReadAllBytes(services));
        var manual = Assert.Single(result.Findings, f => f.RequiresManualWork);
        Assert.Equal("v9.csharp.encoding", manual.Code);
        Assert.DoesNotContain(result.Findings, f => f.Code == "csharp.rewrite.removeUnusedFormatter");
    }
}
