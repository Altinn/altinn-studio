using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

// Merges values as the deploy pipeline does with yq's *: a mapping's fields merge one by one, and any other value
// replaces the one before it, a list too.
internal static class V8Values
{
    public static YamlNode.Mapping Merge(YamlNode.Mapping left, YamlNode.Mapping right)
    {
        var fields = left.Fields.ToList();
        foreach (YamlField field in right.Fields)
        {
            int index = fields.FindIndex(f => f.Name == field.Name);
            if (index < 0)
            {
                fields.Add(field);
            }
            else if (fields[index].Value is YamlNode.Mapping before && field.Value is YamlNode.Mapping after)
            {
                fields[index] = field with { Value = Merge(before, after) };
            }
            else
            {
                fields[index] = field;
            }
        }

        return new YamlNode.Mapping(fields, left.Line == 0 ? right.Line : left.Line);
    }
}

// Reads the values one environment gets, merged, as the settings of deployment/app.yaml, and records what became of
// each of them. The v8 chart's defaults, in charts/app/values.yaml, are what the values leave out.
internal static class V8ValuesReader
{
    // The v8 chart's defaults for autoscaling.
    private const int DefaultMin = 2;
    private const int DefaultMax = 6;
    private const int DefaultReplicas = 2;

    // How long runtime version 9's startup check gives an app to start, by default: 120 checks a second apart, in
    // charts/app/values.yaml. A check that waited no longer before it started needs no delay in v9.
    private const int V9StartupSeconds = 120;

    private const string ClientIdAnnotation = "azure.workload.identity/client-id";
    private const string UseLabel = "azure.workload.identity/use";
    private const string ConnectTimeoutAnnotation = "config.linkerd.io/proxy-outbound-connect-timeout";

    // The values the v8 chart reads, and those under them. The pipeline replaces some of them with its own, which are
    // left out here, since an app's value there has no effect.
    private static readonly string[] ChartReads =
    [
        "replicaCount",
        "singleInstance",
        "autoscaling.enabled",
        "autoscaling.replicas.min",
        "autoscaling.replicas.max",
        "autoscaling.avgCpuUtilization",
        "autoscaling.behavior",
        "resources.requests",
        "resources.limits",
        "podAnnotations",
        "podLabels",
        "podAntiAffinity.enabled",
        "podDisruptionBudget.enabled",
        "podDisruptionBudget.maxUnavailable",
        "terminationGracePeriodSeconds",
        "serviceAccountName",
        "serviceAccount.annotations",
        "automountServiceAccountToken",
        "image.repository",
        "image.tag",
        "image.pullPolicy",
        "image.pullSecrets",
        "service",
        "ipv6.enabled",
        "linkerd.enabled",
        "ingressRoute",
        "volumeMounts",
        "volumes",
        "appSecrets",
        "startup",
        "readiness",
        "liveness",
        "customIngressRoutes",
        "nameOverride",
        "middlewares",
        "environment",
    ];

    // The volumes and mounts every v8 app has, which v9 replaces with its own runtime directory.
    private static readonly string[] OwnVolumes = ["datakeys", "accesstoken", V8Deployment.AppSettingsSecret];

    public static Result Read(YamlNode.Mapping values, V8RouteReader routes)
    {
        var result = new Result();
        HorizontalScaling? horizontal = Horizontal(values, result);
        VerticalScaling? vertical = Vertical(values, result);
        WorkloadIdentity? identity = Identity(values, result);
        HealthCheckTimings? checks = HealthChecks(values, result);
        Shutdown? shutdown = ShutdownOf(values, result);
        Network? network = Annotations(values, result);
        result.Routes = routes.Read(values, result);
        Volumes(values, result);
        Owned(values, result);

        result.Settings = new DeploymentSettings(new Scaling(horizontal, vertical), null)
        {
            Identity = identity,
            HealthChecks = checks,
            Shutdown = shutdown,
            Network = network,
        };
        return result;
    }

    private static HorizontalScaling? Horizontal(YamlNode.Mapping values, Result result)
    {
        if (values["singleInstance"] is YamlNode.Scalar { Kind: YamlScalarKind.Boolean } single)
        {
            if (single.Text == "true")
            {
                result.Set("singleInstance", V8SettingOutcome.Carried);
                result.SetUnder("autoscaling", V8SettingOutcome.NoEffect);
                result.Set("replicaCount", V8SettingOutcome.NoEffect);
                return new HorizontalScaling.SingleInstance();
            }

            result.Set("singleInstance", V8SettingOutcome.LeftOut);
        }

        var autoscaling = values["autoscaling"] as YamlNode.Mapping;
        bool enabled = autoscaling?["enabled"] is not YamlNode.Scalar { Kind: YamlScalarKind.Boolean, Text: "false" };
        if (!enabled)
        {
            result.Set("autoscaling.enabled", V8SettingOutcome.Carried);
            result.SetUnder("autoscaling", V8SettingOutcome.NoEffect);
            YamlNode? count = values["replicaCount"];
            if (count is null)
            {
                return new HorizontalScaling.Fixed(DefaultReplicas);
            }

            if (V8Deployment.Integer(count) is { } replicas and >= 0 and <= HorizontalScaling.MaxReplicas)
            {
                result.Set("replicaCount", V8SettingOutcome.Carried);
                return new HorizontalScaling.Fixed(replicas);
            }

            result.NotApplied("replicaCount", V8SettingReason.Value);
            return null;
        }

        // The chart runs autoscaling, and reads no replica count.
        result.Set("replicaCount", V8SettingOutcome.NoEffect);
        if (autoscaling is null)
        {
            return null;
        }

        result.Set("autoscaling.enabled", V8SettingOutcome.LeftOut);
        // The chart drops what autoscaling/v2 does not have in a behavior.
        result.SetUnder("autoscaling.behavior", V8SettingOutcome.NoEffect);
        bool valid = true;
        int? min = Number("autoscaling.replicas.min", 1, HorizontalScaling.MaxReplicas);
        int? max = Number("autoscaling.replicas.max", 1, HorizontalScaling.MaxReplicas);
        int? cpu = Number("autoscaling.avgCpuUtilization", 1, HorizontalScaling.MaxCpuUtilization);
        ScalingPace? up = null;
        ScalingPace? down = null;
        if (autoscaling["behavior"] is YamlNode.Mapping behavior)
        {
            up = Pace(behavior, "scaleUp", result);
            down = Pace(behavior, "scaleDown", result);
        }

        if (!valid || (min is null && max is null && cpu is null && up is null && down is null))
        {
            return null;
        }

        int fewest = min ?? DefaultMin;
        int most = max ?? DefaultMax;
        if (fewest > most)
        {
            result.NotApplied("autoscaling.replicas.min", V8SettingReason.Value);
            result.NotApplied("autoscaling.replicas.max", V8SettingReason.Value);
            return null;
        }

        return new HorizontalScaling.Autoscaling(fewest, most, cpu, null, up, down);

        int? Number(string key, int lowest, int highest)
        {
            YamlNode? node = Find(values, key);
            if (node is null)
            {
                return null;
            }

            if (V8Deployment.Integer(node) is { } value && value >= lowest && value <= highest)
            {
                result.Set(key, V8SettingOutcome.Carried);
                return value;
            }

            result.NotApplied(key, V8SettingReason.Value);
            valid = false;
            return null;
        }
    }

    // A direction of the chart's behavior, which reads the fields that autoscaling/v2 has and drops the rest.
    private static ScalingPace? Pace(YamlNode.Mapping behavior, string direction, Result result)
    {
        if (behavior[direction] is not YamlNode.Mapping rules)
        {
            return null;
        }

        string key = "autoscaling.behavior." + direction;
        int? wait = null;
        if (rules["stabilizationWindowSeconds"] is { } waitNode)
        {
            if (V8Deployment.Integer(waitNode) is { } seconds and >= 0 and <= ScalingPace.MaxWaitSeconds)
            {
                wait = seconds;
                result.Set(key + ".stabilizationWindowSeconds", V8SettingOutcome.Carried);
            }
            else
            {
                result.NotApplied(key + ".stabilizationWindowSeconds", V8SettingReason.Value);
            }
        }

        ScalingRate? rate = null;
        if (rules["policies"] is { } policies)
        {
            if (
                policies is YamlNode.Sequence { Items.Count: 1 } list
                && list.Items[0] is YamlNode.Mapping policy
                && policy["type"] is YamlNode.Scalar { Text: "Pods" }
                && V8Deployment.Integer(policy["value"]) is { } replicas and >= 1 and <= HorizontalScaling.MaxReplicas
                && V8Deployment.Integer(policy["periodSeconds"])
                    is { } period
                        and >= 1
                        and <= ScalingRate.MaxPeriodSeconds
            )
            {
                rate = new ScalingRate(replicas, period);
                result.Set(key + ".policies", V8SettingOutcome.Carried);
            }
            else
            {
                result.NotApplied(key + ".policies", V8SettingReason.AutoscalingBehavior);
            }
        }

        foreach (string other in new[] { "selectPolicy", "tolerance" })
        {
            if (rules[other] is not null)
            {
                result.NotApplied($"{key}.{other}", V8SettingReason.AutoscalingBehavior);
            }
        }

        return wait is null && rate is null ? null : new ScalingPace(wait, rate);
    }

    private static VerticalScaling.Fixed? Vertical(YamlNode.Mapping values, Result result)
    {
        if (values["resources"] is not YamlNode.Mapping resources)
        {
            return null;
        }

        ComputeResources? requests = Resources(resources, "requests", result);
        ComputeResources? limits = Resources(resources, "limits", result);
        if (
            (requests?.Cpu, limits?.Cpu) is ({ } cpuRequest, { } cpuLimit)
            && cpuRequest.Millicores > cpuLimit.Millicores
        )
        {
            result.NotApplied("resources.requests.cpu", V8SettingReason.Value);
            result.NotApplied("resources.limits.cpu", V8SettingReason.Value);
            requests = ComputeResources.Of(null, requests?.Memory);
            limits = ComputeResources.Of(null, limits?.Memory);
        }

        if (
            (requests?.Memory, limits?.Memory) is ({ } memoryRequest, { } memoryLimit)
            && memoryRequest.Mebibytes > memoryLimit.Mebibytes
        )
        {
            result.NotApplied("resources.requests.memory", V8SettingReason.Value);
            result.NotApplied("resources.limits.memory", V8SettingReason.Value);
            requests = ComputeResources.Of(requests?.Cpu, null);
            limits = ComputeResources.Of(limits?.Cpu, null);
        }

        return requests is null && limits is null ? null : new VerticalScaling.Fixed(requests, limits);
    }

    private static ComputeResources? Resources(YamlNode.Mapping resources, string name, Result result)
    {
        if (resources[name] is not YamlNode.Mapping amounts)
        {
            return null;
        }

        CpuQuantity? cpu = null;
        MemoryQuantity? memory = null;
        foreach (YamlField field in amounts.Fields)
        {
            string key = $"resources.{name}.{field.Name}";
            string? text = field.Value is YamlNode.Scalar { Kind: not YamlScalarKind.Null } scalar ? scalar.Text : null;
            if (field.Name == "cpu" && CpuQuantity.TryParse(text, out CpuQuantity? parsedCpu))
            {
                cpu = parsedCpu;
                result.Set(key, V8SettingOutcome.Carried);
            }
            else if (field.Name == "memory" && MemoryQuantity.TryParse(text, out MemoryQuantity? parsedMemory))
            {
                memory = parsedMemory;
                result.Set(key, V8SettingOutcome.Carried);
            }
            else
            {
                result.NotApplied(key, V8SettingReason.Quantity);
            }
        }

        return ComputeResources.Of(cpu, memory);
    }

    private static WorkloadIdentity? Identity(YamlNode.Mapping values, Result result)
    {
        WorkloadIdentity? identity = null;
        if (Find(values, "serviceAccount.annotations") is YamlNode.Mapping annotations)
        {
            foreach (YamlField field in annotations.Fields)
            {
                string key = "serviceAccount.annotations." + field.Name;
                if (
                    field.Name == ClientIdAnnotation
                    && field.Value is YamlNode.Scalar { Kind: YamlScalarKind.Text } clientId
                    && WorkloadIdentity.Azure.IsClientId(Lower(clientId.Text))
                )
                {
                    identity = new WorkloadIdentity.Azure(Lower(clientId.Text));
                    result.Set(key, V8SettingOutcome.Carried);
                }
                else
                {
                    result.NotApplied(
                        key,
                        field.Name == ClientIdAnnotation
                            ? V8SettingReason.Value
                            : V8SettingReason.ServiceAccountAnnotation
                    );
                }
            }
        }

        if (values["serviceAccountName"] is YamlNode.Scalar { Kind: not YamlScalarKind.Null, Text.Length: > 0 })
        {
            result.NotApplied("serviceAccountName", V8SettingReason.ServiceAccount);
        }

        if (values["podLabels"] is YamlNode.Mapping labels)
        {
            foreach (YamlField field in labels.Fields)
            {
                string key = "podLabels." + field.Name;
                if (field.Name == UseLabel && field.Value is YamlNode.Scalar { Text: "true" })
                {
                    if (identity is not null)
                    {
                        result.Set(key, V8SettingOutcome.LeftOut);
                    }
                    else
                    {
                        result.NotApplied(key, V8SettingReason.ServiceAccount);
                    }
                }
                else
                {
                    result.NotApplied(key, V8SettingReason.PodLabel);
                }
            }
        }

        return identity;
    }

    // A client id in lower case, as Entra ID writes it.
    private static string Lower(string text) =>
        new([.. text.Select(c => c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c)]);

    // The pod annotations, of which the network proxy's connect timeout is a setting of the app.
    private static Network? Annotations(YamlNode.Mapping values, Result result)
    {
        if (values["podAnnotations"] is not YamlNode.Mapping annotations)
        {
            return null;
        }

        Network? network = null;
        foreach (YamlField field in annotations.Fields)
        {
            string key = "podAnnotations." + field.Name;
            if (field.Name != ConnectTimeoutAnnotation)
            {
                result.NotApplied(key, V8SettingReason.PodAnnotation);
            }
            else if (
                field.Value is YamlNode.Scalar scalar
                && Seconds(scalar.Text) is { } seconds and >= 1 and <= Network.MaxConnectTimeoutSeconds
            )
            {
                network = new Network(seconds);
                result.Set(key, V8SettingOutcome.Carried);
            }
            else
            {
                result.NotApplied(key, V8SettingReason.Value);
            }
        }

        return network;
    }

    // Whole seconds of a duration such as 30s, 3000ms or 1m, or null for another value.
    internal static int? Seconds(string duration)
    {
        (string unit, int perSecond, int seconds)[] units = [("ms", 1000, 0), ("s", 1, 1), ("m", 0, 60)];
        foreach ((string unit, int perSecond, int multiplier) in units)
        {
            if (
                duration.EndsWith(unit, StringComparison.Ordinal)
                && int.TryParse(
                    duration.Remove(duration.Length - unit.Length),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out int amount
                )
            )
            {
                if (multiplier > 0)
                {
                    return amount * multiplier;
                }

                return amount % perSecond == 0 ? amount / perSecond : null;
            }
        }

        return null;
    }

    private static HealthCheckTimings? HealthChecks(YamlNode.Mapping values, Result result)
    {
        HealthCheckTiming? startup = Check(values, "startup", result);
        int budget = (startup?.Failures ?? V9StartupSeconds) * (startup?.IntervalSeconds ?? 1);
        HealthCheckTiming? readiness = Check(values, "readiness", result, budget);
        HealthCheckTiming? liveness = Check(values, "liveness", result, budget);
        return startup is null && readiness is null && liveness is null
            ? null
            : new HealthCheckTimings(startup, readiness, liveness);
    }

    // The timing of a check the app turned on. v9 has every check, at the library's paths, so turning one on or off,
    // and its path, are left out.
    private static HealthCheckTiming? Check(YamlNode.Mapping values, string name, Result result, int? budget = null)
    {
        if (values[name] is not YamlNode.Mapping check)
        {
            return null;
        }

        if (check["enabled"] is not YamlNode.Scalar { Text: "true" })
        {
            result.SetUnder(name, V8SettingOutcome.NoEffect);
            result.Set(name + ".enabled", V8SettingOutcome.LeftOut);
            return null;
        }

        result.Set(name + ".enabled", V8SettingOutcome.LeftOut);
        result.Set(name + ".path", V8SettingOutcome.LeftOut);
        if (check["initialDelaySeconds"] is { } delay)
        {
            result.Set(
                name + ".initialDelaySeconds",
                V8Deployment.Integer(delay) is { } seconds && seconds <= budget
                    ? V8SettingOutcome.LeftOut
                    : V8SettingOutcome.NotApplied,
                V8SettingReason.InitialDelay
            );
        }

        int? interval = Value("periodSeconds", HealthCheckTiming.MaxSeconds);
        int? timeout = Value("timeoutSeconds", HealthCheckTiming.MaxSeconds);
        int? failures = Value("failureThreshold", HealthCheckTiming.MaxFailures);
        return interval is null && timeout is null && failures is null
            ? null
            : new HealthCheckTiming(interval, timeout, failures);

        int? Value(string field, int max)
        {
            string key = $"{name}.{field}";
            if (check[field] is not { } node)
            {
                return null;
            }

            if (V8Deployment.Integer(node) is { } value and >= 1 && value <= max)
            {
                result.Set(key, V8SettingOutcome.Carried);
                return value;
            }

            result.NotApplied(key, V8SettingReason.Value);
            return null;
        }
    }

    private static Shutdown? ShutdownOf(YamlNode.Mapping values, Result result)
    {
        if (values["terminationGracePeriodSeconds"] is not { } node)
        {
            return null;
        }

        if (
            V8Deployment.Integer(node) is { } seconds
            && seconds >= Shutdown.MinGracePeriodSeconds
            && seconds <= Shutdown.MaxGracePeriodSeconds
        )
        {
            result.Set("terminationGracePeriodSeconds", V8SettingOutcome.Carried);
            return new Shutdown(seconds);
        }

        result.NotApplied("terminationGracePeriodSeconds", V8SettingReason.Value);
        return null;
    }

    // Each list of volumes or mounts that only has those of every v8 app is left out. A list with another one is not
    // applied, since v9 mounts only its runtime directory.
    private static void Volumes(YamlNode.Mapping values, Result result)
    {
        foreach (string key in new[] { "volumes", "volumeMounts" })
        {
            if (values[key] is not { } list)
            {
                continue;
            }

            bool own =
                list is YamlNode.Sequence sequence
                && sequence.Items.All(item =>
                    item is YamlNode.Mapping volume
                    && volume["name"] is YamlNode.Scalar { Kind: YamlScalarKind.Text } name
                    && OwnVolumes.Contains(name.Text, StringComparer.Ordinal)
                );
            result.Set(key, own ? V8SettingOutcome.LeftOut : V8SettingOutcome.NotApplied, V8SettingReason.Volume);
            if (
                key == "volumeMounts"
                && list is YamlNode.Sequence mounts
                && mounts.Items.Any(item =>
                    item is YamlNode.Mapping mount
                    && mount["name"] is YamlNode.Scalar { Text: V8Deployment.AppSettingsSecret }
                )
            )
            {
                result.MountsAppSettingsSecret = true;
            }
        }
    }

    // The settings of the runtime that v9 decides. Those with the v8 chart's value are left out, and others are not
    // applied. The pipeline sets the image, the service and the route.
    private static void Owned(YamlNode.Mapping values, Result result)
    {
        result.SetUnder("image", V8SettingOutcome.LeftOut);
        result.SetUnder("service", V8SettingOutcome.LeftOut);
        result.SetUnder("ingressRoute", V8SettingOutcome.LeftOut);
        (string Key, string Value)[] defaults =
        [
            ("linkerd.enabled", "true"),
            ("podAntiAffinity.enabled", "true"),
            ("podDisruptionBudget.enabled", "true"),
            ("podDisruptionBudget.maxUnavailable", "1"),
            ("ipv6.enabled", "true"),
            ("automountServiceAccountToken", "false"),
            ("appSecrets.mountPath", "/mnt/app-secrets"),
        ];
        foreach ((string key, string value) in defaults)
        {
            if (Find(values, key) is YamlNode.Scalar scalar)
            {
                result.Set(
                    key,
                    scalar.Text == value ? V8SettingOutcome.LeftOut : V8SettingOutcome.NotApplied,
                    V8SettingReason.Runtime
                );
            }
        }

        foreach (string key in new[] { "appSecrets.additionalSources", "middlewares" })
        {
            if (Find(values, key) is YamlNode.Sequence { Items.Count: 0 })
            {
                result.Set(key, V8SettingOutcome.LeftOut);
            }
        }
    }

    internal static YamlNode? Find(YamlNode.Mapping values, string key)
    {
        YamlNode? node = values;
        foreach (string name in key.Split('.'))
        {
            node = (node as YamlNode.Mapping)?[name];
        }

        return node;
    }

    // What one environment's values give, and what became of each of them.
    internal sealed class Result
    {
        private readonly Dictionary<string, (V8SettingOutcome Outcome, V8SettingReason? Reason)> _outcomes = new(
            StringComparer.Ordinal
        );
        private readonly Dictionary<string, V8SettingOutcome> _under = new(StringComparer.Ordinal);

        public DeploymentSettings Settings { get; set; } = new(new Scaling(null, null), null);

        public bool MountsAppSettingsSecret { get; set; }

        // The routes, which carry over to the environments of their hosts.
        public Dictionary<RuntimeEnvironment, AppRoutes> Routes { get; set; } = [];

        public void Set(string key, V8SettingOutcome outcome, V8SettingReason? reason = null)
        {
            if (!_outcomes.ContainsKey(key))
            {
                _outcomes[key] = (outcome, outcome == V8SettingOutcome.NotApplied ? reason : null);
            }
        }

        public void NotApplied(string key, V8SettingReason reason) => Set(key, V8SettingOutcome.NotApplied, reason);

        // What became of every value under a key that nothing else decides.
        public void SetUnder(string key, V8SettingOutcome outcome)
        {
            if (!_under.ContainsKey(key))
            {
                _under[key] = outcome;
            }
        }

        // What became of each value in a file: what this environment's values made of it, or for a value nothing
        // decided, no effect when the v8 chart does not read it, and not applied when it does.
        public IEnumerable<V8Setting> Outcomes(AppPath file, YamlNode.Mapping own) =>
            V8Deployment
                .Leaves(own, string.Empty)
                .Where(leaf => leaf.Key.Length > 0)
                .Select(leaf =>
                {
                    (V8SettingOutcome outcome, V8SettingReason? reason) = Outcome(leaf.Key);
                    return new V8Setting(file, leaf.Key, leaf.Node.Line, outcome, reason);
                });

        private (V8SettingOutcome, V8SettingReason?) Outcome(string key)
        {
            for (string at = key; at.Length > 0; at = Parent(at))
            {
                if (_outcomes.TryGetValue(at, out var decided))
                {
                    return decided;
                }

                if (_under.TryGetValue(at, out V8SettingOutcome under))
                {
                    return (under, null);
                }
            }

            bool read = ChartReads.Any(r =>
                key == r
                || key.StartsWith(r + ".", StringComparison.Ordinal)
                || r.StartsWith(key + ".", StringComparison.Ordinal)
            );
            return read ? (V8SettingOutcome.NotApplied, V8SettingReason.Runtime) : (V8SettingOutcome.NoEffect, null);
        }

        private static string Parent(string key)
        {
            int dot = key.LastIndexOf('.');
            return dot < 0 ? string.Empty : key.Substring(0, dot);
        }
    }
}
