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
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":3}},"vertical":{"fixed":{"cpu":"0.5","memory":"512Mi"}}}}}""",
            deployment.Spec.Record()
        );
        Assert.Equal(
            [
                "autoscaling.enabled Carried",
                "replicaCount Carried",
                "resources.requests.cpu Carried",
                "resources.requests.memory Carried",
                "resources.limits.memory NotApplied Limit",
            ],
            Outcomes(deployment)
        );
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

    // An environment replaces its scaling, identity and shutdown as a whole, and its health checks one check at a time.
    [Fact]
    public void Read_GivesAnEnvironmentItsOwnHealthChecksShutdownScalingAndIdentity()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                readiness:
                  enabled: true
                  periodSeconds: 5
                liveness:
                  enabled: true
                  periodSeconds: 10
                resources:
                  requests:
                    cpu: 250m
                    memory: 512Mi
                terminationGracePeriodSeconds: 70
                """
            ),
            (
                "deployment/values.tt02.yaml",
                """
                liveness:
                  failureThreshold: 6
                resources:
                  requests:
                    memory: 1Gi
                serviceAccount:
                  annotations:
                    azure.workload.identity/client-id: 0f8fad5b-d9cb-469f-a165-70867728950e
                terminationGracePeriodSeconds: 40
                """
            )
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"vertical":{"fixed":{"cpu":"250m","memory":"512Mi"}}},"health":{"readiness":{"intervalSeconds":5},"liveness":{"intervalSeconds":10}},"shutdown":{"timeoutSeconds":60},"environments":{"tt02":{"scaling":{"vertical":{"fixed":{"cpu":"250m","memory":"1Gi"}}},"identity":{"azure":{"clientId":"0f8fad5b-d9cb-469f-a165-70867728950e"}},"health":{"liveness":{"intervalSeconds":10,"failures":6}},"shutdown":{"timeoutSeconds":30}}}}}""",
            deployment.Spec.Record()
        );
    }

    // The chart reads the replica count only without autoscaling, no memory target, and drops from the behavior what
    // autoscaling/v2 does not have.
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
                      waitSeconds: 60
                """
            )
        );

        Assert.Equal(AppSpec.Default, deployment.Spec);
        Assert.Equal(
            [
                "replicaCount NoEffect",
                "autoscaling.minReplicas NoEffect",
                "autoscaling.targetMemoryUtilizationPercentage NoEffect",
                "autoscaling.behavior.stabilizationWindowSeconds.scaleDown NoEffect",
                "autoscaling.behavior.scaleDown.waitSeconds NoEffect",
            ],
            Outcomes(deployment)
        );
    }

    // v9 decides how fast autoscaling adds and removes replicas, as the v8 chart does by default.
    [Fact]
    public void Read_DoesNotApplyAnotherPaceOfAutoscaling()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                autoscaling:
                  replicas:
                    max: 10
                  behavior:
                    scaleUp:
                      selectPolicy: Max
                    scaleDown:
                      stabilizationWindowSeconds: 300
                      policies:
                        - type: Pods
                          value: 2
                          periodSeconds: 60
                """
            )
        );

        Assert.Equal(
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"autoscaling":{"min":2,"max":10}}}}}""",
            deployment.Spec.Record()
        );
        Assert.Equal(
            [
                "autoscaling.replicas.max Carried",
                "autoscaling.behavior.scaleUp.selectPolicy NotApplied AutoscalingBehavior",
                "autoscaling.behavior.scaleDown.stabilizationWindowSeconds LeftOut",
                "autoscaling.behavior.scaleDown.policies NotApplied AutoscalingBehavior",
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
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"identity":{"azure":{"clientId":"0f8fad5b-d9cb-469f-a165-70867728950e"}},"health":{"startup":{"intervalSeconds":10,"failures":30},"readiness":{"timeoutSeconds":5}},"shutdown":{"timeoutSeconds":290}}}""",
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
                terminationGracePeriodSeconds: 10
                podLabels:
                  azure.workload.identity/use: "true"
                  team: forms
                podAnnotations:
                  config.linkerd.io/proxy-outbound-connect-timeout: 30s
                resources:
                  requests:
                    cpu: 0
                    memory: 1G
                  limits:
                    cpu: 1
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
                "terminationGracePeriodSeconds NotApplied ShutdownTime",
                "podLabels.azure.workload.identity/use NotApplied ServiceAccount",
                "podLabels.team NotApplied PodLabel",
                "podAnnotations.config.linkerd.io/proxy-outbound-connect-timeout NotApplied PodAnnotation",
                "resources.requests.cpu NotApplied Quantity",
                "resources.requests.memory NotApplied Quantity",
                "resources.limits.cpu NotApplied Limit",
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

    // The fleet's two kinds of route: the app's own path on another name of its service owner, which v9 serves for every
    // app of the service owner, and other paths on its service owner's host. A route carries over to the environment of
    // its host, the only one it leads anywhere in.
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
            """{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"environments":{"production":{"routes":{"paths":["/example/api/"]}},"tt02":{"routes":{"paths":["/example/api/"]}}}}}""",
            deployment.Spec.Record()
        );
        Assert.Equal(["customIngressRoutes Carried"], Outcomes(deployment));
        Assert.Empty(deployment.ServiceOwnerHosts);
        Assert.Equal(AppSpec.Default, template.Spec);
        Assert.Equal(["spec.routes LeftOut"], Outcomes(template));
        Assert.Equal(["example-owner.apps.altinn.no"], template.ServiceOwnerHosts);
        Assert.True(template.IsCarriedOver(AppPath.Parse("deployment/templates/example-app-ingress-route.yaml")));
    }

    // Another name of the service owner leads to every app's own path, and to no other.
    [Fact]
    public void Read_DoesNotApplyAnotherPathOnAnotherNameOfTheServiceOwner()
    {
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                """
                customIngressRoutes:
                  - name: example-api-route
                    routes:
                      - kind: Rule
                        match: Host(`example-owner.apps.altinn.no`)&&PathPrefix(`/api/`)||Host(`example-owner.apps.altinn.no`)&&Path(`/api`)
                        services:
                          - name: ttd-example-app-deployment
                            port: 80
                """
            )
        );

        Assert.Equal(["customIngressRoutes NotApplied Route"], Outcomes(deployment));
        Assert.Equal(AppSpec.Default, deployment.Spec);
        Assert.Empty(deployment.ServiceOwnerHosts);
    }

    // Each app of the service owner answers under /<org>/<app>/, and the runtime under its own paths, so a route there
    // would take another's requests.
    [Theory]
    [InlineData("/ttd/other-app/")]
    [InlineData("/ttd/example-app-api/")]
    [InlineData("/ttd/")]
    [InlineData("/runtime/gateway/")]
    [InlineData("/kuberneteswrapper/")]
    public void Read_DoesNotApplyAPathOfTheServiceOwnersAppsOrOfTheRuntime(string path)
    {
        string trimmed = path.TrimEnd('/');
        V8Deployment deployment = Read(
            (
                "deployment/values.yaml",
                $$"""
                customIngressRoutes:
                  - name: example-route
                    routes:
                      - kind: Rule
                        match: Host(`ttd.apps.altinn.no`)&&PathPrefix(`{{path}}`)||Host(`ttd.apps.altinn.no`)&&Path(`{{trimmed}}`)
                        services:
                          - name: ttd-example-app-deployment
                            port: 80
                """
            )
        );

        Assert.Equal(["customIngressRoutes NotApplied Route"], Outcomes(deployment));
        Assert.Equal(AppSpec.Default, deployment.Spec);
        Assert.False(deployment.IsCarriedOver(AppPath.Parse("deployment/values.yaml")));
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

    [Fact]
    public void Parse_RefusesAFileThatIsNotYaml()
    {
        Assert.False(YamlDocument.TryParse("a: [\n"u8, out _, out AppFileError? error));
        Assert.IsType<AppFileError.NotYaml>(error);
    }

    private static List<string> Outcomes(V8Deployment deployment) =>
        [.. deployment.Settings.Select(s => $"{s.Key} {s.Outcome}{(s.Reason is { } r ? " " + r : "")}")];

    // Every case reads here, so each spec read from values files is written and read back as Designer reads it.
    private static V8Deployment Read(params (string Path, string Content)[] files)
    {
        V8Deployment deployment = ReadFiles(files);
        AssertWritesAndReadsBack(deployment.Spec);
        return deployment;
    }

    // The written file gives the same spec: the same record, and the same settings in each environment, those the spec
    // names and those it does not.
    private static void AssertWritesAndReadsBack(AppSpec spec)
    {
        string written = AppSpecWriter.Write(spec);
        AppSpec read = TestAppSource.Spec(written);

        Assert.Equal(spec.Record(), read.Record());
        Assert.Equal(spec, read);
        Assert.Equal(written, AppSpecWriter.Write(read));
        foreach (
            RuntimeEnvironment environment in spec
                .Environments.Select(e => e.Environment)
                .Concat([RuntimeEnvironment.Production, RuntimeEnvironment.TT02, RuntimeEnvironment.Parse("at22")])
                .Distinct()
        )
        {
            Assert.Equal(spec.ForEnvironment(environment), read.ForEnvironment(environment));
        }
    }

    private static V8Deployment ReadFiles((string Path, string Content)[] files)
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
