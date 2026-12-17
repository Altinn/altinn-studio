using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class V8DeploymentTests
{
    private static readonly AppIdentifier _app = AppIdentifier.Parse("ttd", "example-app");

    // The template's values.yaml: the probes on, and the volumes every v8 app has.
    private const string Template = """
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

    [Fact]
    public void Read_LeavesOutWhatEveryV8AppHas()
    {
        V8Deployment deployment = Read(("deployment/values.yaml", Template));

        Assert.Equal(AppSpec.Default, deployment.Spec);
        Assert.False(deployment.MountsAppSettingsSecret);
        Assert.All(deployment.Settings, s => Assert.Equal(V8SettingOutcome.LeftOut, s.Outcome));
        Assert.True(deployment.IsCarriedOver(AppPath.Parse("deployment/values.yaml")));
    }

    // The pipeline reads the settings under deployment, and those at the top in their place.
    [Fact]
    public void Read_CarriesOverScalingUnderDeploymentAndAtTheTop()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                deployment:
                  autoscaling:
                    enabled: false
                  replicaCount: 3
                resources:
                  requests:
                    cpu: 0.5
                    memory: 512Mi
                  limits:
                    memory: 1Gi
                """
            )
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":3}},"vertical":{"fixed":{"requests":{"cpu":"0.5","memory":"512Mi"},"limits":{"memory":"1Gi"}}}}}}""",
            deployment.Spec.Record()
        );
        Assert.All(deployment.Settings, s => Assert.Equal(V8SettingOutcome.Carried, s.Outcome));
    }

    // An environment's file merges with values.yaml, and the spec's environment replaces what differs as a whole.
    [Fact]
    public void Read_GivesAnEnvironmentWhatItsMergedValuesSetDifferently()
    {
        V8Deployment deployment = Read(
            ("deployment/values.yaml", "autoscaling:\n  replicas:\n    min: 2\n    max: 10\n"),
            ("deployment/values.tt02.yaml", "autoscaling:\n  replicas:\n    max: 3\n"),
            ("deployment/values.production.yaml", "autoscaling:\n  replicas:\n    max: 10\n"),
            ("deployment/values.prod.yaml", "replicaCount: 1\n")
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"autoscaling":{"min":2,"max":10}}},"environments":{"tt02":{"scaling":{"horizontal":{"autoscaling":{"min":2,"max":3}}}}}}}""",
            deployment.Spec.Record()
        );
        V8Setting prod = Assert.Single(deployment.Settings, s => s.File.Value == "deployment/values.prod.yaml");
        Assert.Equal(V8SettingOutcome.NoEffect, prod.Outcome);
    }

    // The chart reads the replica count only without autoscaling, and drops from the behavior what autoscaling/v2
    // does not have.
    [Fact]
    public void Read_LeavesOutWhatTheV8ChartNeverRead()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                replicaCount: 1
                autoscaling:
                  minReplicas: 1
                  targetMemoryUtilizationPercentage: 75
                  behavior:
                    stabilizationWindowSeconds:
                      scaleDown: 120
                    scaleDown:
                      stabilizationWindowSeconds: 60
                      policies:
                        - type: Pods
                          value: 2
                          periodSeconds: 30
                """
            )
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"autoscaling":{"min":2,"max":6,"scaleDown":{"waitSeconds":60,"rate":{"replicas":2,"periodSeconds":30}}}}}}}""",
            deployment.Spec.Record()
        );
        Assert.Equal(
            [
                "replicaCount NoEffect",
                "autoscaling.minReplicas NoEffect",
                "autoscaling.targetMemoryUtilizationPercentage NoEffect",
                "autoscaling.behavior.stabilizationWindowSeconds.scaleDown NoEffect",
                "autoscaling.behavior.scaleDown.stabilizationWindowSeconds Carried",
                "autoscaling.behavior.scaleDown.policies Carried",
            ],
            Outcomes(deployment)
        );
    }

    [Fact]
    public void Read_CarriesOverTheRuntimeSettingsOfTheApp()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                terminationGracePeriodSeconds: 300
                serviceAccount:
                  annotations:
                    azure.workload.identity/client-id: 0F8FAD5B-D9CB-469F-A165-70867728950E
                podLabels:
                  azure.workload.identity/use: "true"
                podAnnotations:
                  config.linkerd.io/proxy-outbound-connect-timeout: 3000ms
                startup:
                  enabled: true
                  failureThreshold: 30
                  periodSeconds: 10
                readiness:
                  enabled: true
                  initialDelaySeconds: 15
                  timeoutSeconds: 5
                liveness:
                  enabled: false
                  periodSeconds: 60
                """
            )
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"identity":{"azure":{"clientId":"0f8fad5b-d9cb-469f-a165-70867728950e"}},"healthChecks":{"startup":{"intervalSeconds":10,"failures":30},"readiness":{"timeoutSeconds":5}},"shutdown":{"gracePeriodSeconds":300},"network":{"connectTimeoutSeconds":3}}}""",
            deployment.Spec.Record()
        );
        Assert.DoesNotContain(deployment.Settings, s => s.Outcome == V8SettingOutcome.NotApplied);
    }

    // What v9 does not apply keeps its file, with the reason.
    [Fact]
    public void Read_SaysWhyV9DoesNotApplyASetting()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                serviceAccountName: own-account
                podLabels:
                  azure.workload.identity/use: "true"
                  team: forms
                resources:
                  requests:
                    cpu: 0
                    memory: 1G
                readiness:
                  enabled: true
                  initialDelaySeconds: 600
                image:
                  environment:
                    - name: Key
                      value: value
                linkerd:
                  enabled: false
                volumes:
                  - name: other
                    emptyDir: {}
                """
            )
        );

        Assert.Equal(
            [
                "serviceAccountName NotApplied ServiceAccount",
                "podLabels.azure.workload.identity/use NotApplied ServiceAccount",
                "podLabels.team NotApplied PodLabel",
                "resources.requests.cpu NotApplied Quantity",
                "resources.requests.memory NotApplied Quantity",
                "readiness.enabled LeftOut",
                "readiness.initialDelaySeconds NotApplied InitialDelay",
                "image.environment LeftOut",
                "linkerd.enabled NotApplied Runtime",
                "volumes NotApplied Volume",
            ],
            Outcomes(deployment)
        );
        Assert.False(deployment.IsCarriedOver(AppPath.Parse("deployment/values.yaml")));
    }

    [Fact]
    public void Read_FindsTheMountOfTheKeyVaultCredentials()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                Template.Replace(
                    "volumeMounts:\n",
                    "volumeMounts:\n  - name: altinn-appsettings-secret\n    mountPath: \"/altinn-appsettings-secret\"\n",
                    StringComparison.Ordinal
                )
            )
        );

        Assert.True(deployment.MountsAppSettingsSecret);
        Assert.Equal(AppSpec.Default, deployment.Spec);
    }

    // The fleet's two kinds of route: the app's own path on another name of its service owner, and other paths on its
    // service owner's host. A route carries over to the environment of its host, the only one it leads anywhere in.
    [Fact]
    public void Read_CarriesOverRoutesToTheAppsOwnService()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                customIngressRoutes:
                  - name: example-api-route
                    entryPoints: [http, https]
                    routes:
                      - kind: Rule
                        match: ( (Host(`ttd.apps.tt02.altinn.no`) || Host(`ttd.apps.altinn.no`)) && (PathPrefix(`/example/api/`) || Path(`/example/api`)) )
                        services:
                          - name: ttd-example-app-deployment
                            port: 80
                """
            )
        );
        V8Deployment template = Read(
            (
                "deployment/templates/example-app-ingress-route.yaml",
                """
                apiVersion: traefik.io/v1alpha1
                kind: IngressRoute
                metadata:
                  name: example-app
                spec:
                  entryPoints: [http, https]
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
            )
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"environments":{"production":{"routes":{"hostNames":[],"paths":["/example/api/"]}},"tt02":{"routes":{"hostNames":[],"paths":["/example/api/"]}}}}}""",
            deployment.Spec.Record()
        );
        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"environments":{"production":{"routes":{"hostNames":["example-owner"],"paths":[]}}}}}""",
            template.Spec.Record()
        );
        Assert.Equal(["spec.routes Carried"], Outcomes(template));
    }

    [Theory]
    [InlineData("Host(`ttd.apps.altinn.no`)&&PathPrefix(`/api/`)")]
    [InlineData("Host(`ttd.apps.altinn.no`)&&PathPrefix(`/api/`)||Host(`ttd.apps.altinn.no`)&&Path(`/other`)")]
    [InlineData("Host(`ttd.apps.altinn.no`)&&Path(`/api`)||Path(`/api/`)")]
    [InlineData("HostRegexp(`.*`)")]
    public void Rule_RefusesARuleThatIsNotPathsOnHosts(string rule)
    {
        Assert.Null(V8RouteReader.Rule(rule));
    }

    [Fact]
    public void Read_DoesNotApplyARouteToAnotherService()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                customIngressRoutes:
                  - name: other
                    routes:
                      - kind: Rule
                        match: Host(`ttd.apps.altinn.no`)&&PathPrefix(`/api/`)||Host(`ttd.apps.altinn.no`)&&Path(`/api`)
                        services:
                          - name: example-app-deployment
                            port: 80
                """
            )
        );

        Assert.Equal(["customIngressRoutes NotApplied Route"], Outcomes(deployment));
        Assert.Equal(AppSpec.Default, deployment.Spec);
    }

    [Theory]
    [InlineData("30s", 30)]
    [InlineData("3000ms", 3)]
    [InlineData("1m", 60)]
    [InlineData("1500ms", null)]
    [InlineData("30", null)]
    public void Seconds_ReadsWholeSecondsOfADuration(string duration, int? seconds)
    {
        Assert.Equal(seconds, V8ValuesReader.Seconds(duration));
    }

    [Fact]
    public void Parse_RefusesAFileThatIsNotYaml()
    {
        Assert.False(YamlDocument.TryParse("a: [\n"u8, out _, out AppFileError? error));
        Assert.IsType<AppFileError.NotYaml>(error);
    }

    private static List<string> Outcomes(V8Deployment deployment) =>
        [.. deployment.Settings.Select(s => $"{s.Key} {s.Outcome}{(s.Reason is { } r ? " " + r : "")}")];

    private static V8Deployment Read(params (string Path, string Content)[] files)
    {
        var parsed = files
            .Select(f =>
            {
                Assert.True(
                    YamlDocument.TryParse(Encoding.UTF8.GetBytes(f.Content), out YamlDocument? document, out _),
                    f.Path
                );
                return (Path: AppPath.Parse(f.Path), Document: document!);
            })
            .ToList();
        return V8Deployment.Read(
            _app,
            parsed.Where(f => !f.Path.Value.Contains("/templates/", StringComparison.Ordinal)),
            parsed.Where(f => f.Path.Value.Contains("/templates/", StringComparison.Ordinal))
        );
    }
}
