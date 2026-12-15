using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class AppMetadataPropertiesTests
{
    private const string Id = "csharp.appMetadataProperties";
    private const string Path = "App/logic/Handler.cs";

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Internal.App;

                public sealed class ApplicationMetadata
                {
                    public string Id { get; set; } = "";
                }

                public interface IAppMetadata
                {
                    System.Threading.Tasks.Task<ApplicationMetadata> GetApplicationMetadata();
                    System.Threading.Tasks.Task<string> GetApplicationXACMLPolicy();
                    System.Threading.Tasks.Task<string> GetApplicationBPMNProcess();
                }
                """
            )
        )
    );

    private static Task<UpgradeRun> Run(TestApp app, bool compiled)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(
            compiled ? snapshot.Given(V8Project.Value, _v8.Value) : snapshot,
            new AppMetadataProperties()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadsThePropertyWhereACallIsAwaitedOrBlockedOn(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Path,
                """
                using System.Threading.Tasks;
                using Altinn.App.Core.Internal.App;

                public class Handler
                {
                    private readonly IAppMetadata _appMetadata;
                    public Handler(IAppMetadata appMetadata) => _appMetadata = appMetadata;

                    public string Id => _appMetadata.GetApplicationMetadata().Result.Id;

                    public async Task<string> Run(IAppMetadata other)
                    {
                        var application = await _appMetadata.GetApplicationMetadata(); // the metadata
                        var policy = await this._appMetadata.GetApplicationXACMLPolicy();
                        var process = await other.GetApplicationBPMNProcess().ConfigureAwait(false);
                        var again = (await _appMetadata.GetApplicationMetadata()).Id;
                        return application.Id + policy + process + again;
                    }
                }
                """
            );

        var run = await Run(app, compiled);

        Assert.Equal(
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Internal.App;

            public class Handler
            {
                private readonly IAppMetadata _appMetadata;
                public Handler(IAppMetadata appMetadata) => _appMetadata = appMetadata;

                public string Id => _appMetadata.ApplicationMetadata.Id;

                public async Task<string> Run(IAppMetadata other)
                {
                    var application = _appMetadata.ApplicationMetadata; // the metadata
                    var policy = this._appMetadata.XacmlPolicy;
                    var process = other.ProcessDefinition;
                    var again = (_appMetadata.ApplicationMetadata).Id;
                    return application.Id + policy + process + again;
                }
            }
            """,
            run.Text(Path)
        );
        var findings = run.Step(Id).Findings;
        Assert.Equal(5, findings.Count);
        Assert.All(
            findings,
            finding =>
                Assert.Equal(
                    ("csharp.rewrite.readMetadataProperties", FindingKind.Changed),
                    (finding.Code, finding.Kind)
                )
        );
        Assert.Equal([9, 13, 14, 15, 16], findings.Select(finding => finding.Evidence[0].Line).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesACallThatIsNotAwaitedWhereItIsMadeAndSaysSo(bool compiled)
    {
        const string code = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Internal.App;

            public class Handler(IAppMetadata appMetadata)
            {
                public Task<ApplicationMetadata> Load() => appMetadata.GetApplicationMetadata();
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled);

        Assert.Equal(code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.reviewUnawaitedMetadata", FindingKind.Warning), (finding.Code, finding.Kind));
        Assert.Equal(6, finding.Evidence[0].Line);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesTheMethodsOfOtherTypes(bool compiled)
    {
        const string code = """
            using System.Threading.Tasks;

            public class MyClient
            {
                public Task<string> GetApplicationMetadata() => Task.FromResult("");
            }

            public class Handler(MyClient client)
            {
                public async Task<string> Run() => await client.GetApplicationMetadata();
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WithTheProjectAReceiverIsKnownByItsTypeWhereverItIsDeclared()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/Base.cs",
                """
                using Altinn.App.Core.Internal.App;

                public abstract class Base(IAppMetadata metadata)
                {
                    protected IAppMetadata Metadata { get; } = metadata;
                }
                """
            )
            .WithFile(
                Path,
                """
                using System.Threading.Tasks;
                using Altinn.App.Core.Internal.App;

                public class Handler(IAppMetadata metadata) : Base(metadata)
                {
                    public async Task<string> Run() => await Metadata.GetApplicationXACMLPolicy();
                }
                """
            );

        var syntax = await Run(app, compiled: false);
        var compiled = await Run(app, compiled: true);

        Assert.Equal(app.ReadText(Path), syntax.Text(Path));
        Assert.Contains("=> Metadata.XacmlPolicy;", compiled.Text(Path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithTheProjectATypeOfTheAppWithTheSameNameIsLeft()
    {
        const string code = """
            using System.Threading.Tasks;

            namespace Mine;

            public interface IAppMetadata
            {
                Task<string> GetApplicationXACMLPolicy();
            }

            public class Handler(IAppMetadata metadata)
            {
                public async Task<string> Run() => await metadata.GetApplicationXACMLPolicy();
            }
            """;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: true);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }
}
