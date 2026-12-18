using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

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

    // Every case runs here, so each app.yaml the upgrade writes is read back, and the upgrade runs again on what it left.
    private static async Task<UpgradeRun> Run(TestApp app, bool compiled = false)
    {
        var written = new List<AppSpec>();
        var run = await UpgradeRun.Of(
            V8App.Snapshot(app, compiled, () => _v8.Value),
            new DeploymentSpec { Wrote = written.Add }
        );

        if (written is [.., var decided])
            AssertReadsAs(decided, run.Text(AppYaml));
        else
            Assert.Equal(
                app.Paths.Contains(AppYaml) ? app.ReadText(AppYaml) : null,
                run.Has(AppYaml) ? run.Text(AppYaml) : null
            );

        await AssertChangesNothingOnItsOwnResult(run);
        return run;
    }

    // The file, read as Designer reads it, gives the spec the upgrade decided: the same record, and the same settings in
    // each environment, those the spec names and those it does not.
    private static void AssertReadsAs(AppSpec decided, string text)
    {
        var description = AppDescriptionReader.Describe(
            [AppPath.Parse(AppYaml)],
            _ => System.Text.Encoding.UTF8.GetBytes(text)
        );
        var file = Assert.IsType<AppDescription.CustomApp>(description).SpecFile;
        if (file is AppSpecFile.Present.Invalid invalid)
            Assert.Fail(
                $"The upgrade wrote an app.yaml that is not valid: {string.Join("; ", invalid.Problems.Select(p => $"{p.Path} {p.Message}"))}\n{text}"
            );
        var read = Assert.IsType<AppSpecFile.Present.Valid>(file).Spec;

        Assert.Equal(decided.Record(), read.Record());
        Assert.Equal(decided, read);
        Assert.Equal(text, AppSpecWriter.Write(read));
        foreach (
            var environment in decided
                .Environments.Select(e => e.Environment)
                .Concat([RuntimeEnvironment.Production, RuntimeEnvironment.TT02, RuntimeEnvironment.Parse("at22")])
                .Distinct()
        )
            Assert.Equal(decided.ForEnvironment(environment), read.ForEnvironment(environment));
    }

    // The upgrade runs again on the app it left: it changes no file, says it changed none, and reports only what it
    // reported the first time.
    private static async Task AssertChangesNothingOnItsOwnResult(UpgradeRun first)
    {
        var written = new List<AppSpec>();
        var second = await UpgradeRun.Of(first.Result, new DeploymentSpec { Wrote = written.Add });

        Assert.Empty(written);
        Assert.Equal(first.Result.Paths, second.Result.Paths);
        foreach (var path in first.Result.Paths)
            Assert.Equal(first.Bytes(path.Value), second.Bytes(path.Value));
        var before = first.Step(Id).Findings.Select(Line).ToHashSet(StringComparer.Ordinal);
        var again = second.Step(Id).Findings;
        Assert.All(again, f => Assert.Contains(Line(f), before));
        Assert.DoesNotContain(again, f => f.Kind == FindingKind.Changed);

        static string Line(Finding f) =>
            $"{f.Kind} {f.Code} {f.Message} {string.Join(",", f.Evidence.Select(e => $"{e.Path.Value}:{e.Line}:{e.Symbol}"))}";
    }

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

    // Each environment sets health checks, shutdown, scaling and identity differently, and app.yaml has an
    // environment's secrets already.
    [Fact]
    public async Task WritesWhatEachEnvironmentSetsDifferently()
    {
        var app = App(
                """
                readiness:
                  enabled: true
                liveness:
                  enabled: true
                  periodSeconds: 10
                  failureThreshold: 3
                startup:
                  enabled: true
                  periodSeconds: 5
                  failureThreshold: 60
                autoscaling:
                  replicas:
                    min: 2
                    max: 10
                resources:
                  requests:
                    cpu: 250m
                    memory: 512Mi
                serviceAccount:
                  annotations:
                    azure.workload.identity/client-id: 0f8fad5b-d9cb-469f-a165-70867728950e
                podLabels:
                  azure.workload.identity/use: "true"
                terminationGracePeriodSeconds: 120
                """
            )
            .WithFile(
                "deployment/values.tt02.yaml",
                """
                liveness:
                  timeoutSeconds: 5
                startup:
                  failureThreshold: 30
                autoscaling:
                  enabled: false
                replicaCount: 1
                resources:
                  requests:
                    memory: 1Gi
                serviceAccount:
                  annotations:
                    azure.workload.identity/client-id: 7c9e6679-7425-40de-944b-e07fc1f90ae7
                terminationGracePeriodSeconds: 40
                """
            )
            .WithFile(
                "deployment/values.production.yaml",
                """
                autoscaling:
                  replicas:
                    max: 20
                """
            )
            .WithFile(
                AppYaml,
                """
                apiVersion: altinn.studio/v1
                kind: App
                spec:
                  environments:
                    tt02:
                      secrets:
                        names:
                          - test-api-key
                """
            )
            .WithFile(
                "App/logic/Client.cs",
                """
                using Altinn.App.Core.Internal.Secrets;

                namespace App.Logic;

                public class Client(ISecretsClient secrets)
                {
                    public System.Threading.Tasks.Task<string> Key() => secrets.GetSecretAsync("shared-api-key");
                }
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
                vertical:
                  fixed:
                    cpu: 250m
                    memory: 512Mi
              secrets:
                names:
                  - shared-api-key
              identity:
                azure:
                  clientId: 0f8fad5b-d9cb-469f-a165-70867728950e
              health:
                startup:
                  intervalSeconds: 5
                  failures: 60
                liveness:
                  intervalSeconds: 10
                  failures: 3
              shutdown:
                timeoutSeconds: 110
              environments:
                production:
                  scaling:
                    horizontal:
                      autoscaling:
                        min: 2
                        max: 20
                tt02:
                  scaling:
                    horizontal:
                      fixed:
                        replicas: 1
                    vertical:
                      fixed:
                        cpu: 250m
                        memory: 1Gi
                  secrets:
                    names:
                      - test-api-key
                  identity:
                    azure:
                      clientId: 7c9e6679-7425-40de-944b-e07fc1f90ae7
                  health:
                    startup:
                      intervalSeconds: 5
                      failures: 30
                    liveness:
                      intervalSeconds: 10
                      timeoutSeconds: 5
                      failures: 3
                  shutdown:
                    timeoutSeconds: 30

            """,
            run.Text(AppYaml)
        );
        Assert.False(run.Has("deployment/values.tt02.yaml"));
        Assert.Contains(
            "environments.tt02.identity, environments.tt02.health, environments.tt02.shutdown",
            Assert.Single(run.Step(Id).Findings, f => f.Code == "v9.deployment.appYaml").Message,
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
        Assert.Equal([new Evidence(AppPath.Parse(Values), 17, "replicaCount")], noEffect.Evidence);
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
            [new Evidence(AppPath.Parse("deployment/templates/example-app-ingress-route.yaml"), 6, "spec.routes")],
            hosts.Evidence
        );
    }

    // Each app of the service owner answers under its own path under /ttd/, so a route there stays where v8 has it and
    // the developer decides.
    [Fact]
    public async Task KeepsARouteUnderThePathOfTheServiceOwnersApps()
    {
        var app = App(
            $"""
            {TemplateValues}
            customIngressRoutes:
              - name: example-route
                routes:
                  - kind: Rule
                    match: Host(`ttd.apps.altinn.no`)&&PathPrefix(`/ttd/example-app-api/`)||Host(`ttd.apps.altinn.no`)&&Path(`/ttd/example-app-api`)
                    services:
                      - name: ttd-example-app-deployment
                        port: 80
            """
        );

        var run = await Run(app);

        Assert.False(run.Has(AppYaml));
        Assert.True(run.Has(Values));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var route = Assert.Single(step.Findings, f => f.Code == "v9.deployment.notApplied");
        Assert.Equal(FindingKind.Manual, route.Kind);
        Assert.Contains("outside /ttd/, where each app", route.Message, StringComparison.Ordinal);
        Assert.Contains("/runtime/ and /kuberneteswrapper/", route.Message, StringComparison.Ordinal);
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

    // The names are listed only where app.yaml lists no secrets, and the finding says so only then.
    [Theory]
    [InlineData("  secrets:\n    names:\n      - shared-api-key\n", false)]
    [InlineData("  secrets:\n    names:\n      - other-key\n", false)]
    [InlineData("  shutdown:\n    timeoutSeconds: 60\n", true)]
    public async Task ReportsOnlyTheSecretsItLists(string spec, bool listed)
    {
        var existing = $"apiVersion: altinn.studio/v1\nkind: App\nspec:\n{spec}";
        var app = App()
            .WithFile(AppYaml, existing)
            .WithFile(
                "App/logic/Client.cs",
                """
                using Altinn.App.Core.Internal.Secrets;

                namespace App.Logic;

                public class Client(ISecretsClient secrets)
                {
                    public System.Threading.Tasks.Task<string> Key() => secrets.GetSecretAsync("shared-api-key");
                }
                """
            );

        var run = await Run(app, compiled: true);

        var findings = run.Step(Id).Findings;
        if (listed)
        {
            Assert.Equal(
                "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  secrets:\n    names:\n      - shared-api-key\n"
                    + spec,
                run.Text(AppYaml)
            );
            Assert.Contains(findings, f => f.Code == "v9.deployment.secretsNames");
        }
        else
        {
            Assert.Equal(existing, run.Text(AppYaml));
            Assert.DoesNotContain(findings, f => f.Code == "v9.deployment.secretsNames");
        }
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
