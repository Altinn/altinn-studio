using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V7ToV8;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class V7InterfacesTests
{
    private const string Path = "App/Handler.cs";
    private static readonly Lazy<CSharpProject> _project = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Interface;
                public interface IData {}
                public interface IApplication {}
                public interface IAppResources {}
                public interface ITaskEvents {}
                """
            )
        )
    );

    private static Task<UpgradeRun> Run(string code, bool compiled)
    {
        var app = UpgradeRun.Snapshot(TestApp.Empty().WithFile(Path, code));
        return UpgradeRun.Of(app.WithAnalysis(V7Code.Analysis, compiled ? _project.Value : null), new V7Interfaces());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportsEachNamespaceOnceIncludingTypesUsedOnlyInParameters(bool compiled)
    {
        var run = await Run(
            """
            using Altinn.App.Core.Interface;
            using Altinn.App.Core.Interface; // keep
            class Handler
            {
                IData? data;
                Handler(IData data) { this.data = data; }
                void Set(IApplication application, IAppResources resources) {}
            }
            """,
            compiled
        );
        var text = run.Text(Path);
        Assert.DoesNotContain("using Altinn.App.Core.Interface;", text);
        Assert.Contains("// keep", text);
        Assert.Contains("IDataClient? data;", text);
        Assert.Contains("Handler(IDataClient data)", text);
        Assert.Contains("Set(IApplicationClient application,", text);
        Assert.Single(
            text.Split('\n'),
            line => line.Contains("using Altinn.App.Core.Internal.App;", StringComparison.Ordinal)
        );
        Assert.Single(
            text.Split('\n'),
            line => line.Contains("using Altinn.App.Core.Internal.Data;", StringComparison.Ordinal)
        );
        Assert.All(run.Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritesAQualifiedNameAloneAndAvoidsAConflictingTarget(bool compiled)
    {
        var run = await Run(
            """
            using Alias = global::Altinn.App.Core.Interface.IData;
            using Altinn.App.Core.Interface;
            class IDataClient {}
            class Handler { Alias a; IData b; Altinn.App.Core.Interface.IApplication c; }
            """,
            compiled
        );
        Assert.Contains("using Alias = global::Altinn.App.Core.Internal.Data.IDataClient;", run.Text(Path));
        // The app has a class IDataClient, so only that interface is written from global::.
        Assert.Contains(
            "Alias a; global::Altinn.App.Core.Internal.Data.IDataClient b; IApplicationClient c;",
            run.Text(Path)
        );
        Assert.Contains("using Altinn.App.Core.Internal.App;", run.Text(Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAnAppsOwnTypesAndAliases(bool compiled)
    {
        const string code =
            "using IData = System.String; class IApplication {} class Handler { IData d; IApplication a; }";
        var run = await Run(code, compiled);
        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsTheMissingTaskEventsContract(bool compiled)
    {
        var run = await Run("class Handler : Altinn.App.Core.Interface.ITaskEvents {}", compiled);
        Assert.Equal(FindingKind.Manual, Assert.Single(run.Findings).Kind);
    }

    [Theory]
    [InlineData("IAppEvents", "App", "IAppEvents")]
    [InlineData("IApplication", "App", "IApplicationClient")]
    [InlineData("IAppResources", "App", "IAppResources")]
    [InlineData("IAuthentication", "Auth", "IAuthenticationClient")]
    [InlineData("IAuthorization", "Auth", "IAuthorizationClient")]
    [InlineData("IData", "Data", "IDataClient")]
    [InlineData("IDSF", "Registers", "IPersonClient")]
    [InlineData("IER", "Registers", "IOrganizationClient")]
    [InlineData("IEvents", "Events", "IEventsClient")]
    [InlineData("IInstance", "Instances", "IInstanceClient")]
    [InlineData("IInstanceEvent", "Instances", "IInstanceEventClient")]
    [InlineData("IPersonLookup", "Registers", "IPersonClient")]
    [InlineData("IPersonRetriever", "Registers", "IPersonClient")]
    [InlineData("IPrefill", "Prefill", "IPrefill")]
    [InlineData("IProcess", "Process", "IProcessClient")]
    [InlineData("IProfile", "Profile", "IProfileClient")]
    [InlineData("IRegister", "Registers", "IAltinnPartyClient")]
    [InlineData("ISecrets", "Secrets", "ISecretsClient")]
    [InlineData("IUserTokenProvider", "Auth", "IUserTokenProvider")]
    public async Task ImportsTheServiceForEachMovedInterface(string before, string service, string after)
    {
        var run = await Run($"using Altinn.App.Core.Interface; class C {{ {before} field; }}", false);
        Assert.Contains($"using Altinn.App.Core.Internal.{service};", run.Text(Path));
        Assert.Contains($"class C {{ {after} field; }}", run.Text(Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacesGlobalImportsWithTheImportsEachFileNeeds(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/Global.cs", "global using Altinn.App.Core.Interface;")
            .WithFile(Path, "class Handler { IData data; }");
        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).WithAnalysis(V7Code.Analysis, compiled ? _project.Value : null),
            new V7Interfaces()
        );
        Assert.Empty(run.Text("App/Global.cs"));
        Assert.Contains("using Altinn.App.Core.Internal.Data;", run.Text(Path));
        Assert.Contains("IDataClient data;", run.Text(Path));
    }
}
