using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class PlatformHttpExceptionApisTests
{
    private const string Id = "csharp.platformHttpExceptionApis";
    private const string Path = "App/logic/Client.cs";

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                using System.Net.Http;
                using System.Threading.Tasks;

                namespace Altinn.App.Core.Helpers;

                public class PlatformHttpException : System.Exception
                {
                    public PlatformHttpException(HttpResponseMessage response, string message) : base(message) =>
                        Response = response;

                    public HttpResponseMessage Response { get; }

                    public static Task<PlatformHttpException> CreateAsync(HttpResponseMessage response) =>
                        Task.FromResult(new PlatformHttpException(response, ""));
                }
                """
            )
        )
    );

    // Without the project the migration has only what the code says. With it, the compiler says what a name means.
    private static Task<UpgradeRun> Run(TestApp app, bool compiled) =>
        UpgradeRun.Of(V8App.Snapshot(app, compiled, () => _v8.Value), new PlatformHttpExceptionApis());

    private static Task<UpgradeRun> Run(string code, bool compiled) =>
        Run(TestApp.Empty().WithFile(Path, code), compiled);

    [Fact]
    public async Task RecognizesExceptionThroughAGlobalAliasOutsideTheApp()
    {
        var project = _v8.Value.WithLinkedSource(
            "global using Failure = Altinn.App.Core.Helpers.PlatformHttpException;"
        );
        var app = TestApp
            .Empty()
            .WithFile(
                Path,
                """
                using System.Net;
                using System.Net.Http;
                class Client
                {
                    Failure Error() => new Failure(new HttpResponseMessage(HttpStatusCode.NotFound), "gone");
                }
                """
            );

        var run = await UpgradeRun.Of(V8App.Snapshot(app, true, () => project), new PlatformHttpExceptionApis());

        Assert.Contains("new Failure(HttpStatusCode.NotFound,", run.Text(Path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenamesCreateAsyncAndGivesTheConstructorTheStatusCodeOfABuiltResponse(bool compiled)
    {
        var run = await Run(
            """
            using System.Net;
            using System.Net.Http;
            using System.Threading.Tasks;
            using Altinn.App.Core.Helpers;

            public class Client
            {
                public static async Task Ensure(HttpResponseMessage response)
                {
                    throw await PlatformHttpException.CreateAsync(response); // copies the body
                }

                public static PlatformHttpException Error(HttpStatusCode statusCode) =>
                    new(new HttpResponseMessage(statusCode), $"Platform returned {statusCode}");

                public PlatformHttpException NotFound() =>
                    new PlatformHttpException(new HttpResponseMessage(HttpStatusCode.NotFound), message: "gone");

                public PlatformHttpException Gone(string body) =>
                    new PlatformHttpException(message: body, response: new HttpResponseMessage(statusCode: HttpStatusCode.Gone));

                public PlatformHttpException Implicit()
                {
                    PlatformHttpException exception = new(new(HttpStatusCode.BadGateway), "bad");
                    return exception;
                }

                public Altinn.App.Core.Helpers.PlatformHttpException Qualified() =>
                    new Altinn.App.Core.Helpers.PlatformHttpException(
                        new HttpResponseMessage(HttpStatusCode.NotFound), "boom");
            }
            """,
            compiled
        );

        Assert.Equal(
            """
            using System.Net;
            using System.Net.Http;
            using System.Threading.Tasks;
            using Altinn.App.Core.Helpers;

            public class Client
            {
                public static async Task Ensure(HttpResponseMessage response)
                {
                    throw await PlatformHttpException.Create(response); // copies the body
                }

                public static PlatformHttpException Error(HttpStatusCode statusCode) =>
                    new(statusCode, $"Platform returned {statusCode}");

                public PlatformHttpException NotFound() =>
                    new PlatformHttpException(HttpStatusCode.NotFound, message: "gone");

                public PlatformHttpException Gone(string body) =>
                    new PlatformHttpException(message: body, statusCode: HttpStatusCode.Gone);

                public PlatformHttpException Implicit()
                {
                    PlatformHttpException exception = new(HttpStatusCode.BadGateway, "bad");
                    return exception;
                }

                public Altinn.App.Core.Helpers.PlatformHttpException Qualified() =>
                    new Altinn.App.Core.Helpers.PlatformHttpException(
                        HttpStatusCode.NotFound, "boom");
            }
            """,
            run.Text(Path)
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.All(step.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.All(step.Findings, finding => Assert.Equal("csharp.rewrite.replaceHttpResponse", finding.Code));
        Assert.Equal([10, 14, 17, 20, 24, 30], step.Findings.Select(finding => finding.Evidence[0].Line));
        Assert.Equal(AppPath(Path), step.Findings[0].Evidence[0].Path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsAResponseThatMayHaveABodyOrHeadersAndLeavesIt(bool compiled)
    {
        const string code = """
            using System.Net;
            using System.Net.Http;
            using Altinn.App.Core.Helpers;

            public class Client
            {
                public PlatformHttpException Given(HttpResponseMessage response, string content) =>
                    new PlatformHttpException(response, content);

                public PlatformHttpException Local()
                {
                    HttpResponseMessage response = Build(HttpStatusCode.NotFound);
                    return new PlatformHttpException(response, "gone");
                }

                public PlatformHttpException Bare() => new PlatformHttpException(new HttpResponseMessage(), "boom");

                public PlatformHttpException WithBody() =>
                    new PlatformHttpException(
                        new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("why") },
                        "bad"
                    );

                private static HttpResponseMessage Build(HttpStatusCode status) => new(status);
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        var findings = run.Step(Id).Findings;
        Assert.All(findings, finding => Assert.Equal(FindingKind.Manual, finding.Kind));
        Assert.All(findings, finding => Assert.Equal("csharp.rewrite.reviewHttpResponse", finding.Code));
        Assert.Equal([8, 13, 16, 19], findings.Select(finding => finding.Evidence[0].Line));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesWhatV9ReadsAsV8DidAndCodeThatIsNotTheException(bool compiled)
    {
        const string code = """
            using System.Net;
            using System.Threading.Tasks;
            using Altinn.App.Core.Helpers;

            public static class SomethingElse
            {
                public static Task CreateAsync(PlatformHttpException ex) => Task.CompletedTask;
            }

            public class Client
            {
                public Task Run(PlatformHttpException ex) => SomethingElse.CreateAsync(ex);

                public int Status(PlatformHttpException ex) => (int)ex.Response.StatusCode;

                public PlatformHttpException Migrated(HttpStatusCode statusCode) =>
                    new PlatformHttpException(statusCode, "already v9");

                public PlatformHttpException Named(string body, HttpStatusCode status) =>
                    new PlatformHttpException(message: body, statusCode: status);
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAnExceptionOfTheAppWithTheSameName(bool compiled)
    {
        const string code = """
            using System.Net;
            using System.Net.Http;
            using System.Threading.Tasks;

            namespace Mine;

            public class PlatformHttpException(HttpResponseMessage response, string message) : System.Exception(message)
            {
                public static Task<PlatformHttpException> CreateAsync(HttpResponseMessage response) =>
                    Task.FromResult(new PlatformHttpException(response, ""));
            }

            public class Client
            {
                public Task<PlatformHttpException> Create(HttpResponseMessage response) =>
                    PlatformHttpException.CreateAsync(response);

                public PlatformHttpException Fail() =>
                    new PlatformHttpException(new HttpResponseMessage(HttpStatusCode.NotFound), "gone");
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WithoutTheProjectANameThatDoesNotReferToTheLibraryIsLeft()
    {
        // Only the project file imports the namespace, which the code does not show.
        const string code = """
            public class Client
            {
                public async Task Ensure(HttpResponseMessage response) =>
                    throw await PlatformHttpException.CreateAsync(response);
            }
            """;

        var run = await Run(code, compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WithTheProjectAResponseIsKnownByItsTypeWhereverItComesFrom()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/Base.cs",
                """
                using System.Net.Http;

                public abstract class Base
                {
                    protected HttpResponseMessage Last { get; } = new();
                }
                """
            )
            .WithFile(
                Path,
                """
                using Altinn.App.Core.Helpers;

                public class Client : Base
                {
                    public PlatformHttpException Fail() => new PlatformHttpException(Last, "failed");
                }
                """
            );

        var syntax = await Run(app, compiled: false);
        var compiled = await Run(app, compiled: true);

        Assert.Empty(syntax.Step(Id).Findings);
        var finding = Assert.Single(compiled.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.reviewHttpResponse", 5), (finding.Code, finding.Evidence[0].Line));
    }

    private static Altinn.Studio.Common.Domain.App.AppPath AppPath(string path) =>
        Altinn.Studio.Common.Domain.App.AppPath.Parse(path);
}
