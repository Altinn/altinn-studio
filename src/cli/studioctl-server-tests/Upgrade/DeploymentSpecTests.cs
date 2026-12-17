using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class DeploymentSpecTests
{
    private const string Id = DeploymentSpec.MigrationId;
    private const string AppYaml = "deployment/app.yaml";
    private const string Values = "deployment/values.yaml";

    // The template's values.yaml: the probes on, and the volumes every v8 app has.
    private const string TemplateValues = """
        volumeMounts:
          - name: datakeys
            mountPath: /mnt/keys
          - name: accesstoken
            mountPath: "/accesstoken"
        volumes:
          - name : datakeys
            persistentVolumeClaim:
              claimName: keys
          - name: accesstoken
            secret:
              secretName: accesstoken
        readiness:
          enabled: true
        liveness:
          enabled: true
        """;

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Internal.Secrets
                {
                    public interface ISecretsClient
                    {
                        System.Threading.Tasks.Task<string> GetSecretAsync(string secretName);
                    }
                }
                """
            )
        )
    );

    // A v8 app with its deployment folder as the template has it: a Helm chart with the template's values.
    private static TestApp App(string values = TemplateValues) =>
        TestApp
            .Empty()
            .WithFile("App/config/applicationmetadata.json", """{"id":"ttd/example-app"}""")
            .WithFile("deployment/Chart.yaml", "apiVersion: v1\nname: deployment\nversion: 1.1.0\n")
            .WithFile("deployment/.helmignore", ".DS_Store\n")
            .WithFile(Values, values);

    private static Task<UpgradeRun> Run(TestApp app, bool compiled = false) =>
        UpgradeRun.Of(V8App.Snapshot(app, compiled, () => _v8.Value), new DeploymentSpec());

    [Fact]
    public async Task RemovesTheChartWhenV9DoesWhatItAskedFor()
    {
        var run = await Run(App());

        Assert.False(run.Has(AppYaml));
        Assert.False(run.Has(Values));
        Assert.False(run.Has("deployment/Chart.yaml"));
        Assert.False(run.Has("deployment/.helmignore"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.All(step.Findings, f => Assert.Equal("v9.deployment.removed", f.Code));
    }

    [Fact]
    public async Task WritesAppYamlFromTheValuesOfEachEnvironment()
    {
        var app = App(
                $"""
                {TemplateValues}
                autoscaling:
                  replicas:
                    min: 2
                    max: 10
                  avgCpuUtilization: 70
                resources:
                  requests:
                    cpu: 250m
                    memory: 512Mi
                terminationGracePeriodSeconds: 120
                """
            )
            .WithFile(
                "deployment/values.tt02.yaml",
                """
                deployment:
                  autoscaling:
                    enabled: false
                  replicaCount: 1
                """
            );

        var run = await Run(app);

        Assert.Equal(
            """
            apiVersion: altinn.studio/v1
            kind: App
            spec:
              scaling:
                horizontal:
                  autoscaling:
                    min: 2
                    max: 10
                    cpuUtilization: 70
                vertical:
                  fixed:
                    cpu: 250m
                    memory: 512Mi
              shutdown:
                timeoutSeconds: 110
              environments:
                tt02:
                  scaling:
                    horizontal:
                      fixed:
                        replicas: 1

            """,
            run.Text(AppYaml)
        );
        Assert.False(run.Has(Values));
        Assert.False(run.Has("deployment/values.tt02.yaml"));
        Assert.False(run.Has("deployment/Chart.yaml"));
        var written = Assert.Single(run.Step(Id).Findings, f => f.Code == "v9.deployment.appYaml");
        Assert.Contains(
            "scaling.horizontal, scaling.vertical, shutdown, environments.tt02.scaling.horizontal",
            written.Message,
            StringComparison.Ordinal
        );
    }

    // A file with a setting v9 does not apply stays, with the chart, and the person is told what to do instead.
    [Fact]
    public async Task KeepsAFileWithASettingV9DoesNotApply()
    {
        var run = await Run(
            App(
                $"""
                {TemplateValues}
                replicaCount: 3
                serviceAccountName: own-account
                podLabels:
                  azure.workload.identity/use: "true"
                resources:
                  requests:
                    cpu: 100m
                """
            )
        );

        Assert.True(run.Has(Values));
        Assert.True(run.Has("deployment/Chart.yaml"));
        Assert.Contains("cpu: 100m", run.Text(AppYaml), StringComparison.Ordinal);
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var notApplied = step.Findings.Where(f => f.Code == "v9.deployment.notApplied").ToList();
        Assert.Equal(2, notApplied.Count);
        Assert.All(notApplied, f => Assert.Equal(FindingKind.Manual, f.Kind));
        Assert.Contains(
            "system:serviceaccount:default:ttd-example-app-deployment",
            notApplied[0].Message,
            StringComparison.Ordinal
        );
        var noEffect = Assert.Single(step.Findings, f => f.Code == "v9.deployment.noEffect");
        Assert.Equal(
            [new Evidence(Altinn.Studio.Common.Domain.App.AppPath.Parse(Values), 17, "replicaCount")],
            noEffect.Evidence
        );
    }

    [Fact]
    public async Task KeepsWhatAppYamlSetsAlready()
    {
        var app = App(
                $"{TemplateValues}\nreplicaCount: 3\nautoscaling:\n  enabled: false\nresources:\n  requests:\n    memory: 1Gi\n  limits:\n    memory: 2Gi\n"
            )
            .WithFile(
                AppYaml,
                "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  scaling:\n    horizontal:\n      single: {}\n"
            );

        var run = await Run(app);

        Assert.Equal(
            """
            apiVersion: altinn.studio/v1
            kind: App
            spec:
              scaling:
                horizontal:
                  single: {}
                vertical:
                  fixed:
                    memory: 1Gi

            """,
            run.Text(AppYaml)
        );
        var findings = run.Step(Id).Findings;
        Assert.Contains(
            "Added scaling.vertical to deployment/app.yaml",
            Assert.Single(findings, f => f.Code == "v9.deployment.appYaml").Message,
            StringComparison.Ordinal
        );
        var limit = Assert.Single(findings, f => f.Code == "v9.deployment.notApplied");
        Assert.Equal(FindingKind.Warning, limit.Kind);
        Assert.Contains("v9 does not apply resources.limits.memory", limit.Message, StringComparison.Ordinal);
    }

    // v9 serves the app's own path on each other name of its service owner, so a route that leads only there goes.
    [Fact]
    public async Task RemovesTheIngressRouteToAnotherNameOfTheServiceOwner()
    {
        var app = App()
            .WithFile(
                "deployment/templates/example-app-ingress-route.yaml",
                """
                apiVersion: traefik.io/v1alpha1
                kind: IngressRoute
                metadata:
                  name: example-app
                spec:
                  entryPoints:
                  - http
                  - https
                  routes:
                  - kind: Rule
                    match: Host(`example-owner.apps.altinn.no`)&&PathPrefix(`/ttd/example-app/`)||Host(`example-owner.apps.altinn.no`)&&Path(`/ttd/example-app`)
                    middlewares:
                    - name: hsts-header
                    - name: ttd-example-app-deployment
                    services:
                    - name: ttd-example-app-deployment
                      port: 80
                """
            );

        var run = await Run(app);

        Assert.False(run.Has(AppYaml));
        Assert.False(run.Has("deployment/templates/example-app-ingress-route.yaml"));
        Assert.False(run.Has("deployment/Chart.yaml"));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var hosts = Assert.Single(step.Findings, f => f.Code == "v9.deployment.serviceOwnerHosts");
        Assert.Equal(FindingKind.Info, hosts.Kind);
        Assert.Contains("/ttd/example-app/ on example-owner.apps.altinn.no", hosts.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                new Evidence(
                    Altinn.Studio.Common.Domain.App.AppPath.Parse(
                        "deployment/templates/example-app-ingress-route.yaml"
                    ),
                    6,
                    "spec.routes"
                ),
            ],
            hosts.Evidence
        );
    }

    // The code read as v8 compiled it: a name the compiler knows as a constant is listed. Without the compiler, only a
    // string is.
    [Theory]
    [InlineData(true, "\n    names:\n      - shared-api-key\n      - example-app--Token\n")]
    [InlineData(false, "\n    all: true\n")]
    public async Task ListsTheSecretsTheCodeReads(bool compiled, string secrets)
    {
        var app = App()
            .WithFile(
                "App/logic/Client.cs",
                """
                using Altinn.App.Core.Internal.Secrets;

                namespace App.Logic;

                public class Client(ISecretsClient secrets)
                {
                    private const string TokenName = "example-app--Token";

                    public async System.Threading.Tasks.Task<string> Key() =>
                        await secrets.GetSecretAsync("shared-api-key") + await secrets.GetSecretAsync(TokenName);
                }
                """
            );

        var run = await Run(app, compiled);

        Assert.Equal($"apiVersion: altinn.studio/v1\nkind: App\nspec:\n  secrets:{secrets}", run.Text(AppYaml));
        Assert.Contains(
            run.Step(Id).Findings,
            f => f.Code == (compiled ? "v9.deployment.secretsNames" : "v9.deployment.secretsAll")
        );
    }

    [Fact]
    public async Task GivesEverySecretToAnAppThatReadsTheWholeVault()
    {
        var app = App()
            .WithFile(
                "App/Program.cs",
                """
                var builder = WebApplication.CreateBuilder(args);
                builder.AddAzureKeyVaultAsConfigProvider();
                """
            );

        var run = await Run(app);

        Assert.Equal("apiVersion: altinn.studio/v1\nkind: App\nspec:\n  secrets:\n    all: true\n", run.Text(AppYaml));
        var finding = Assert.Single(run.Step(Id).Findings, f => f.Code == "v9.deployment.secretsAll");
        Assert.Equal(FindingKind.Warning, finding.Kind);
        Assert.Contains("AddAzureKeyVaultAsConfigProvider", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesAnInvalidAppYamlAndTheValuesAsTheyAre()
    {
        var app = App($"{TemplateValues}\nreplicaCount: 3\n").WithFile(AppYaml, "kind: App\n");

        var run = await Run(app);

        Assert.Equal("kind: App\n", run.Text(AppYaml));
        Assert.True(run.Has(Values));
        Assert.Equal("v9.deployment.appYamlInvalid", Assert.Single(run.Step(Id).Findings).Code);
    }
}
