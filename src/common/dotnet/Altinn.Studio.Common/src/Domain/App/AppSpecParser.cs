using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

// Reads deployment/app.yaml as an AppSpec, or gives the problems that keep it from being one. A field it does not
// know is a problem, so a field that a later version of the file adds is never silently ignored.
internal sealed class AppSpecParser
{
    private const string Fixed = "fixed";
    private const string Autoscaling = "autoscaling";
    private const string Single = "single";
    private const string Horizontal = "horizontal";
    private const string Vertical = "vertical";
    private const string ScalingField = "scaling";
    private const string SecretsField = "secrets";
    private const string IdentityField = "identity";
    private const string RoutesField = "routes";
    private const string HealthChecksField = "healthChecks";
    private const string ShutdownField = "shutdown";
    private const string NetworkField = "network";
    private const string RuntimeVersionField = "runtimeVersion";
    private const string EnvironmentsField = "environments";
    private const string Requests = "requests";
    private const string Limits = "limits";

    // The settings that the spec and each environment can have, in the order the file has them.
    private static readonly string[] SettingsFields =
    [
        ScalingField,
        SecretsField,
        IdentityField,
        RoutesField,
        HealthChecksField,
        ShutdownField,
        NetworkField,
    ];

    // Deeper than any valid file, to keep nesting bounded.
    private const int MaxDepth = 32;

    // The build gets the record in one environment variable and writes it in one argument, and Linux takes at most
    // 128 KiB for either. No valid file is near this.
    private const int MaxRecordKibibytes = 32;

    private readonly List<AppSpecProblem> _problems = [];
    private readonly string _text;
    private TextLines _lines;

    private AppSpecParser(string text)
    {
        _text = text;
    }

    public static AppSpecFile.Present Read(ReadOnlyMemory<byte> content) =>
        TextContent.TryDecode(content.Span, out TextContent? text)
            ? Read(text.Value)
            : AppSpecFile.Present.Invalid.Of(new AppSpecProblem.NotUtf8("/", null));

    public static AppSpecFile.Present Read(string text)
    {
        // The spec is built from the reader's values before the reader goes. A field that is there twice is a problem
        // the parser gives, so the reader does not stop at it and the file's other problems are found too.
        using var reader = new NanoYamlReader(maxDepth: MaxDepth, allowDuplicateKeys: true);
        var parser = new AppSpecParser(text);
        AppSpec? spec;
        try
        {
            spec = parser.Document(reader);
        }
        finally
        {
            parser._lines.Dispose();
        }

        if (parser._problems.Count > 0)
        {
            // The parser reads a mapping's fields before what is in them, so it does not find the problems in the
            // order of the file.
            AppSpecProblem[] problems =
            [
                .. parser._problems.OrderBy(p => p.Range?.Start.Line ?? 0).ThenBy(p => p.Range?.Start.Column ?? 0),
            ];
            return new AppSpecFile.Present.Invalid(problems[0], problems.Skip(1));
        }

        if (spec is null)
        {
            throw new InvalidOperationException("The parser gave neither a spec nor a problem.");
        }

        return Encoding.UTF8.GetByteCount(spec.Record()) > MaxRecordKibibytes * 1024
            ? AppSpecFile.Present.Invalid.Of(new AppSpecProblem.RecordTooLarge("/", null, MaxRecordKibibytes))
            : new AppSpecFile.Present.Valid(spec);
    }

    private AppSpec? Document(NanoYamlReader reader)
    {
        if (!reader.TryRead(_text, out NanoYamlValue root, out NanoReadError error))
        {
            Add(
                "/",
                Range(error.Index, error.EndIndex ?? error.Index),
                (p, r) =>
                    error.Kind == NanoReadErrorKind.DepthExceeded
                        ? new AppSpecProblem.TooDeep(p, r, MaxDepth)
                        : new AppSpecProblem.NotYaml(p, r, error.Kind, error.ToString())
            );
            return null;
        }

        int count = reader.DocumentCount;
        if (count == 1)
        {
            return Root(root);
        }

        Add(
            "/",
            range: null,
            (p, r) => count == 0 ? new AppSpecProblem.Empty(p, r) : new AppSpecProblem.SeveralDocuments(p, r, count)
        );
        return null;
    }

    private AppSpec? Root(NanoYamlValue node)
    {
        if (Mapping(node, string.Empty) is not { } root)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(root, string.Empty, "apiVersion", "kind", "spec");
        Constant(root, fields, string.Empty, "apiVersion", AppSpec.ApiVersion);
        Constant(root, fields, string.Empty, "kind", AppSpec.Kind);
        if (!fields.TryGetValue("spec", out NanoYamlValue specNode))
        {
            return Spec(null);
        }

        return Mapping(specNode, "/spec") is { } spec ? Spec(spec) : null;
    }

    private AppSpec? Spec(NanoYamlValue? node)
    {
        const string path = "/spec";
        Dictionary<string, NanoYamlValue> fields = node is { } present
            ? Fields(present, path, [RuntimeVersionField, .. SettingsFields, EnvironmentsField])
            : [];

        RuntimeVersion? runtimeVersion = null;
        if (fields.TryGetValue(RuntimeVersionField, out NanoYamlValue versionNode))
        {
            string versionPath = $"{path}/{RuntimeVersionField}";
            if (Integer(versionNode, versionPath) is { } number)
            {
                if (number.Value is { } value && RuntimeVersion.TryCreate(value, out RuntimeVersion version))
                {
                    runtimeVersion = version;
                }
                else
                {
                    Add(
                        versionPath,
                        versionNode,
                        (p, r) => new AppSpecProblem.NotARuntimeVersion(p, r, number.Text, RuntimeVersion.First)
                    );
                }
            }
        }

        DeploymentSettings? settings = Settings(fields, path);
        List<EnvironmentSettings>? environments = fields.TryGetValue(
            EnvironmentsField,
            out NanoYamlValue environmentsNode
        )
            ? Environments(environmentsNode, $"{path}/{EnvironmentsField}")
            : [];
        return settings is null || environments is null
            ? null
            : new AppSpec(
                runtimeVersion,
                settings,
                [.. environments.OrderBy(e => e.Environment.RegistryName, StringComparer.Ordinal)]
            );
    }

    private List<EnvironmentSettings>? Environments(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        var environments = new List<EnvironmentSettings>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        bool valid = true;
        foreach (NanoYamlProperty entry in mapping.EnumerateObject())
        {
            if (Key(entry.Key, path) is not { } name)
            {
                valid = false;
                continue;
            }

            string environmentPath = $"{path}/{AppFileJson.Escape(name)}";
            // The runtime calls production prod, but the file uses the name that Designer and the values files use.
            if (name == "prod" || !RuntimeEnvironment.TryParse(name, out RuntimeEnvironment environment))
            {
                valid = false;
                Add(environmentPath, entry.Key, (p, r) => new AppSpecProblem.UnknownEnvironment(p, r, name));
                continue;
            }

            if (!names.Add(name))
            {
                valid = false;
                Add(environmentPath, entry.Key, (p, r) => new AppSpecProblem.DuplicateField(p, r, name));
                continue;
            }

            if (Mapping(entry.Value, environmentPath) is not { } environmentNode)
            {
                valid = false;
                continue;
            }

            DeploymentSettings? settings = Settings(
                Fields(environmentNode, environmentPath, SettingsFields),
                environmentPath
            );
            if (settings is null)
            {
                valid = false;
                continue;
            }

            environments.Add(
                new EnvironmentSettings(
                    environment,
                    settings.Scaling.Horizontal,
                    settings.Scaling.Vertical,
                    settings.Secrets
                )
                {
                    Identity = settings.Identity,
                    Routes = settings.Routes,
                    HealthChecks = settings.HealthChecks,
                    Shutdown = settings.Shutdown,
                    Network = settings.Network,
                }
            );
        }

        return valid ? environments : null;
    }

    private DeploymentSettings? Settings(Dictionary<string, NanoYamlValue> fields, string path)
    {
        bool valid = true;
        var scaling = new Scaling(null, null);
        if (fields.TryGetValue(ScalingField, out NanoYamlValue scalingNode))
        {
            Scaling? parsed = ScalingOf(scalingNode, $"{path}/{ScalingField}");
            valid &= parsed is not null;
            scaling = parsed ?? scaling;
        }

        SecretAccess? secrets = null;
        if (fields.TryGetValue(SecretsField, out NanoYamlValue secretsNode))
        {
            secrets = Secrets(secretsNode, $"{path}/{SecretsField}");
            valid &= secrets is not null;
        }

        WorkloadIdentity? identity = Optional(fields, path, IdentityField, IdentityOf, ref valid);
        AppRoutes? routes = Optional(fields, path, RoutesField, RoutesOf, ref valid);
        HealthCheckTimings? healthChecks = Optional(fields, path, HealthChecksField, HealthChecksOf, ref valid);
        Shutdown? shutdown = Optional(fields, path, ShutdownField, ShutdownOf, ref valid);
        Network? network = Optional(fields, path, NetworkField, NetworkOf, ref valid);

        return valid
            ? new DeploymentSettings(scaling, secrets)
            {
                Identity = identity,
                Routes = routes,
                HealthChecks = healthChecks,
                Shutdown = shutdown,
                Network = network,
            }
            : null;
    }

    // A setting that the file can leave out, or null when it does. A setting that is there and not valid makes the
    // settings not valid.
    private static T? Optional<T>(
        Dictionary<string, NanoYamlValue> fields,
        string path,
        string name,
        Func<NanoYamlValue, string, T?> read,
        ref bool valid
    )
        where T : class
    {
        if (!fields.TryGetValue(name, out NanoYamlValue node))
        {
            return null;
        }

        T? value = read(node, $"{path}/{name}");
        valid &= value is not null;
        return value;
    }

    private WorkloadIdentity? IdentityOf(NanoYamlValue node, string path)
    {
        if (Variant(node, path, "azure") is not var (name, value))
        {
            return null;
        }

        string variantPath = $"{path}/{name}";
        if (Mapping(value, variantPath) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, variantPath, "clientId");
        if (!fields.TryGetValue("clientId", out NanoYamlValue clientIdNode))
        {
            Add($"{variantPath}/clientId", mapping, (p, r) => new AppSpecProblem.MissingField(p, r, "clientId"));
            return null;
        }

        string clientIdPath = $"{variantPath}/clientId";
        if (String(clientIdNode, clientIdPath) is not { } clientId)
        {
            return null;
        }

        if (!WorkloadIdentity.Azure.IsClientId(clientId))
        {
            Add(clientIdPath, clientIdNode, (p, r) => new AppSpecProblem.NotAClientId(p, r, clientId));
            return null;
        }

        return new WorkloadIdentity.Azure(clientId);
    }

    private AppRoutes? RoutesOf(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, "hostNames", "paths");
        if (fields.Count == 0)
        {
            Add(path, mapping, (p, r) => new AppSpecProblem.NoneSet(p, r, ["hostNames", "paths"]));
            return null;
        }

        List<string>? hostNames = fields.TryGetValue("hostNames", out NanoYamlValue hostNamesNode)
            ? Strings(
                hostNamesNode,
                $"{path}/hostNames",
                AppRoutes.IsHostName,
                (p, r, value) => new AppSpecProblem.NotAHostName(p, r, value)
            )
            : [];
        List<string>? paths = fields.TryGetValue("paths", out NanoYamlValue pathsNode)
            ? Strings(
                pathsNode,
                $"{path}/paths",
                AppRoutes.IsPath,
                (p, r, value) => new AppSpecProblem.NotARoutePath(p, r, value)
            )
            : [];
        return hostNames is null || paths is null ? null : new AppRoutes([.. hostNames], [.. paths]);
    }

    // A list of strings that are each valid and each there once.
    private List<string>? Strings(
        NanoYamlValue node,
        string path,
        Func<string, bool> isValid,
        Func<string, TextRange?, string, AppSpecProblem> invalid
    )
    {
        if (!Plain(node, path))
        {
            return null;
        }

        if (node.Type != NanoYamlType.Sequence)
        {
            Add(path, node, (p, r) => new AppSpecProblem.NotAList(p, r));
            return null;
        }

        var values = new List<string>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        bool valid = true;
        int i = 0;
        foreach (NanoYamlValue item in node.EnumerateArray())
        {
            string itemPath = $"{path}/{i.ToString(CultureInfo.InvariantCulture)}";
            i++;
            if (String(item, itemPath) is not { } value)
            {
                valid = false;
            }
            else if (!isValid(value))
            {
                valid = false;
                Add(itemPath, item, (p, r) => invalid(p, r, value));
            }
            else if (!listed.Add(value))
            {
                valid = false;
                Add(itemPath, item, (p, r) => new AppSpecProblem.DuplicateValue(p, r, value));
            }
            else
            {
                values.Add(value);
            }
        }

        return valid ? values : null;
    }

    private HealthCheckTimings? HealthChecksOf(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        string[] checks = ["startup", "readiness", "liveness"];
        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, checks);
        if (fields.Count == 0)
        {
            Add(path, mapping, (p, r) => new AppSpecProblem.NoneSet(p, r, [.. checks]));
            return null;
        }

        bool valid = true;
        HealthCheckTiming? startup = Optional(fields, path, "startup", TimingOf, ref valid);
        HealthCheckTiming? readiness = Optional(fields, path, "readiness", TimingOf, ref valid);
        HealthCheckTiming? liveness = Optional(fields, path, "liveness", TimingOf, ref valid);
        return valid ? new HealthCheckTimings(startup, readiness, liveness) : null;
    }

    private HealthCheckTiming? TimingOf(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        string[] names = ["intervalSeconds", "timeoutSeconds", "failures"];
        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, names);
        if (fields.Count == 0)
        {
            Add(path, mapping, (p, r) => new AppSpecProblem.NoneSet(p, r, [.. names]));
            return null;
        }

        bool valid = true;
        int? interval = OptionalInteger(fields, path, "intervalSeconds", 1, HealthCheckTiming.MaxSeconds, ref valid);
        int? timeout = OptionalInteger(fields, path, "timeoutSeconds", 1, HealthCheckTiming.MaxSeconds, ref valid);
        int? failures = OptionalInteger(fields, path, "failures", 1, HealthCheckTiming.MaxFailures, ref valid);
        return valid ? new HealthCheckTiming(interval, timeout, failures) : null;
    }

    private Shutdown? ShutdownOf(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, "gracePeriodSeconds");
        int? seconds = Required(
            mapping,
            fields,
            path,
            "gracePeriodSeconds",
            Shutdown.MinGracePeriodSeconds,
            Shutdown.MaxGracePeriodSeconds
        );
        return seconds is { } value ? new Shutdown(value) : null;
    }

    private Network? NetworkOf(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, "connectTimeoutSeconds");
        int? seconds = Required(mapping, fields, path, "connectTimeoutSeconds", 1, Network.MaxConnectTimeoutSeconds);
        return seconds is { } value ? new Network(value) : null;
    }

    private ScalingPace? PaceOf(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, "waitSeconds", "rate");
        if (fields.Count == 0)
        {
            Add(path, mapping, (p, r) => new AppSpecProblem.NoneSet(p, r, ["waitSeconds", "rate"]));
            return null;
        }

        bool valid = true;
        int? wait = OptionalInteger(fields, path, "waitSeconds", 0, ScalingPace.MaxWaitSeconds, ref valid);
        ScalingRate? rate = Optional(fields, path, "rate", RateOf, ref valid);
        return valid ? new ScalingPace(wait, rate) : null;
    }

    private ScalingRate? RateOf(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, "replicas", "periodSeconds");
        int? replicas = Required(mapping, fields, path, "replicas", 1, HorizontalScaling.MaxReplicas);
        int? period = Required(mapping, fields, path, "periodSeconds", 1, ScalingRate.MaxPeriodSeconds);
        return replicas is { } count && period is { } seconds ? new ScalingRate(count, seconds) : null;
    }

    private int? OptionalInteger(
        Dictionary<string, NanoYamlValue> fields,
        string path,
        string name,
        int min,
        int max,
        ref bool valid
    )
    {
        if (!fields.TryGetValue(name, out NanoYamlValue node))
        {
            return null;
        }

        int? value = Integer(node, $"{path}/{name}", min, max);
        valid &= value is not null;
        return value;
    }

    private Scaling? ScalingOf(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, Horizontal, Vertical);
        if (fields.Count == 0)
        {
            Add(path, mapping, (p, r) => new AppSpecProblem.NoneSet(p, r, [Horizontal, Vertical]));
            return null;
        }

        bool hasHorizontal = fields.TryGetValue(Horizontal, out NanoYamlValue horizontalNode);
        HorizontalScaling? horizontal = hasHorizontal ? HorizontalOf(horizontalNode, $"{path}/{Horizontal}") : null;
        bool hasVertical = fields.TryGetValue(Vertical, out NanoYamlValue verticalNode);
        VerticalScaling? vertical = hasVertical ? VerticalOf(verticalNode, $"{path}/{Vertical}") : null;
        bool valid = (!hasHorizontal || horizontal is not null) && (!hasVertical || vertical is not null);
        return valid ? new Scaling(horizontal, vertical) : null;
    }

    private HorizontalScaling? HorizontalOf(NanoYamlValue node, string path)
    {
        if (Variant(node, path, Fixed, Autoscaling, Single) is not var (name, value))
        {
            return null;
        }

        string variantPath = $"{path}/{name}";
        if (Mapping(value, variantPath) is not { } mapping)
        {
            return null;
        }

        if (name == Fixed)
        {
            Dictionary<string, NanoYamlValue> fixedFields = Fields(mapping, variantPath, "replicas");
            int? replicas = Required(mapping, fixedFields, variantPath, "replicas", 0, HorizontalScaling.MaxReplicas);
            return replicas is { } count ? new HorizontalScaling.Fixed(count) : null;
        }

        if (name == Single)
        {
            // It has no fields yet, so each one is a field it does not know.
            if (mapping.Count == 0)
            {
                return new HorizontalScaling.SingleInstance();
            }

            Fields(mapping, variantPath);
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(
            mapping,
            variantPath,
            "min",
            "max",
            "cpuUtilization",
            "memoryUtilization",
            "scaleUp",
            "scaleDown"
        );
        int? min = Required(mapping, fields, variantPath, "min", 1, HorizontalScaling.MaxReplicas);
        int? max = Required(mapping, fields, variantPath, "max", 1, HorizontalScaling.MaxReplicas);
        bool valid = true;
        int? cpuUtilization = OptionalInteger(
            fields,
            variantPath,
            "cpuUtilization",
            1,
            HorizontalScaling.MaxCpuUtilization,
            ref valid
        );
        int? memoryUtilization = OptionalInteger(
            fields,
            variantPath,
            "memoryUtilization",
            1,
            HorizontalScaling.MaxMemoryUtilization,
            ref valid
        );
        ScalingPace? scaleUp = Optional(fields, variantPath, "scaleUp", PaceOf, ref valid);
        ScalingPace? scaleDown = Optional(fields, variantPath, "scaleDown", PaceOf, ref valid);
        if (min is not { } fewest || max is not { } most || !valid)
        {
            return null;
        }

        if (fewest > most)
        {
            Add(variantPath, mapping, (p, r) => new AppSpecProblem.MinAboveMax(p, r, fewest, most));
            return null;
        }

        return new HorizontalScaling.Autoscaling(fewest, most, cpuUtilization, memoryUtilization, scaleUp, scaleDown);
    }

    private VerticalScaling.Fixed? VerticalOf(NanoYamlValue node, string path)
    {
        if (Variant(node, path, Fixed) is not var (name, value))
        {
            return null;
        }

        string variantPath = $"{path}/{name}";
        if (Mapping(value, variantPath) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, variantPath, Requests, Limits);
        if (fields.Count == 0)
        {
            Add(variantPath, mapping, (p, r) => new AppSpecProblem.NoneSet(p, r, [Requests, Limits]));
            return null;
        }

        bool hasRequests = fields.TryGetValue(Requests, out NanoYamlValue requestsNode);
        ComputeResources? requests = hasRequests ? Resources(requestsNode, $"{variantPath}/{Requests}") : null;
        bool hasLimits = fields.TryGetValue(Limits, out NanoYamlValue limitsNode);
        ComputeResources? limits = hasLimits ? Resources(limitsNode, $"{variantPath}/{Limits}") : null;
        if ((hasRequests && requests is null) || (hasLimits && limits is null))
        {
            return null;
        }

        if (
            requests?.Cpu is { } cpuRequest
            && limits?.Cpu is { } cpuLimit
            && cpuRequest.Millicores > cpuLimit.Millicores
        )
        {
            Add(
                variantPath,
                mapping,
                (p, r) => new AppSpecProblem.CpuRequestAboveLimit(p, r, cpuRequest.Value, cpuLimit.Value)
            );
            return null;
        }

        if (
            requests?.Memory is { } memoryRequest
            && limits?.Memory is { } memoryLimit
            && memoryRequest.Mebibytes > memoryLimit.Mebibytes
        )
        {
            Add(
                variantPath,
                mapping,
                (p, r) => new AppSpecProblem.MemoryRequestAboveLimit(p, r, memoryRequest.Value, memoryLimit.Value)
            );
            return null;
        }

        return new VerticalScaling.Fixed(requests, limits);
    }

    private ComputeResources? Resources(NanoYamlValue node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, "cpu", "memory");
        if (fields.Count == 0)
        {
            Add(path, mapping, (p, r) => new AppSpecProblem.NoneSet(p, r, ["cpu", "memory"]));
            return null;
        }

        CpuQuantity? cpu = null;
        if (fields.TryGetValue("cpu", out NanoYamlValue cpuNode))
        {
            // An amount of CPU can be a number too, such as 0.5.
            string cpuPath = $"{path}/cpu";
            if (Scalar(cpuNode, cpuPath) is { } scalar)
            {
                string scalarText = Text(scalar);
                if (scalar.Type is not (NanoYamlType.String or NanoYamlType.Integer or NanoYamlType.Float))
                {
                    Add(cpuPath, cpuNode, (p, r) => new AppSpecProblem.NotAStringOrNumber(p, r, scalarText));
                    return null;
                }

                if (!CpuQuantity.TryParse(scalarText, out cpu))
                {
                    Add(cpuPath, cpuNode, (p, r) => new AppSpecProblem.NotACpuQuantity(p, r, scalarText));
                    return null;
                }
            }
            else
            {
                return null;
            }
        }

        MemoryQuantity? memory = null;
        if (fields.TryGetValue("memory", out NanoYamlValue memoryNode))
        {
            string memoryPath = $"{path}/memory";
            if (String(memoryNode, memoryPath) is not { } text)
            {
                return null;
            }

            if (!MemoryQuantity.TryParse(text, out memory))
            {
                Add(memoryPath, memoryNode, (p, r) => new AppSpecProblem.NotAMemoryQuantity(p, r, text));
                return null;
            }
        }

        return ComputeResources.Of(cpu, memory);
    }

    private SecretAccess? Secrets(NanoYamlValue node, string path)
    {
        if (Variant(node, path, "names", "all") is not var (name, value))
        {
            return null;
        }

        string variantPath = $"{path}/{name}";
        if (name == "all")
        {
            if (Scalar(value, variantPath) is not { } scalar)
            {
                return null;
            }

            if (!scalar.TryGetBool(out bool all))
            {
                Add(variantPath, value, (p, r) => new AppSpecProblem.NotABoolean(p, r, Text(scalar)));
                return null;
            }

            if (all)
            {
                return new SecretAccess.All();
            }

            Add(variantPath, value, (p, r) => new AppSpecProblem.AllIsFalse(p, r));
            return null;
        }

        if (!Plain(value, variantPath))
        {
            return null;
        }

        if (value.Type != NanoYamlType.Sequence)
        {
            Add(variantPath, value, (p, r) => new AppSpecProblem.NotAList(p, r));
            return null;
        }

        var names = new List<string>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        bool valid = true;
        int i = 0;
        foreach (NanoYamlValue item in value.EnumerateArray())
        {
            string itemPath = $"{variantPath}/{i.ToString(CultureInfo.InvariantCulture)}";
            i++;
            if (String(item, itemPath) is not { } secret)
            {
                valid = false;
            }
            else if (!SecretAccess.IsSecretName(secret))
            {
                valid = false;
                Add(itemPath, item, (p, r) => new AppSpecProblem.NotASecretName(p, r, secret));
            }
            else if (!listed.Add(secret))
            {
                valid = false;
                Add(itemPath, item, (p, r) => new AppSpecProblem.DuplicateSecretName(p, r, secret));
            }
            else
            {
                names.Add(secret);
            }
        }

        if (!valid)
        {
            return null;
        }

        return names.Count == 0 ? new SecretAccess.None() : new SecretAccess.Named(names[0], names.Skip(1));
    }

    // A choice between variants that the name of its one field picks, such as fixed or autoscaling.
    private (string Name, NanoYamlValue Value)? Variant(NanoYamlValue node, string path, params string[] variants)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, path, variants);
        if (fields.Count == 1 && fields.Count == mapping.Count)
        {
            KeyValuePair<string, NanoYamlValue> only = fields.Single();
            return (only.Key, only.Value);
        }

        if (fields.Count != 1)
        {
            Add(path, mapping, (p, r) => new AppSpecProblem.NotOneOf(p, r, [.. variants]));
        }

        return null;
    }

    private Dictionary<string, NanoYamlValue> Fields(NanoYamlValue mapping, string path, params string[] known)
    {
        var fields = new Dictionary<string, NanoYamlValue>(StringComparer.Ordinal);
        foreach (NanoYamlProperty entry in mapping.EnumerateObject())
        {
            if (Key(entry.Key, path) is not { } name)
            {
                continue;
            }

            string fieldPath = $"{path}/{AppFileJson.Escape(name)}";
            if (Array.IndexOf(known, name) < 0)
            {
                Add(fieldPath, entry.Key, (p, r) => new AppSpecProblem.UnknownField(p, r, name, [.. known]));
            }
            else if (fields.ContainsKey(name))
            {
                Add(fieldPath, entry.Key, (p, r) => new AppSpecProblem.DuplicateField(p, r, name));
            }
            else
            {
                fields[name] = entry.Value;
            }
        }

        return fields;
    }

    private string? Key(NanoYamlValue node, string path)
    {
        if (!Plain(node, path))
        {
            return null;
        }

        if (node.Type == NanoYamlType.String)
        {
            return node.GetString();
        }

        Add(path, node, (p, r) => new AppSpecProblem.KeyNotAString(p, r));
        return null;
    }

    private void Constant(
        NanoYamlValue mapping,
        Dictionary<string, NanoYamlValue> fields,
        string path,
        string name,
        string expected
    )
    {
        string fieldPath = $"{path}/{name}";
        if (!fields.TryGetValue(name, out NanoYamlValue node))
        {
            Add(fieldPath, mapping, (p, r) => new AppSpecProblem.MissingConstant(p, r, name, expected));
        }
        else if (String(node, fieldPath) is { } value && value != expected)
        {
            Add(fieldPath, node, (p, r) => new AppSpecProblem.NotTheConstant(p, r, name, expected, value));
        }
    }

    private int? Required(
        NanoYamlValue mapping,
        Dictionary<string, NanoYamlValue> fields,
        string path,
        string name,
        int min,
        int max
    )
    {
        if (fields.TryGetValue(name, out NanoYamlValue node))
        {
            return Integer(node, $"{path}/{name}", min, max);
        }

        Add(path + "/" + name, mapping, (p, r) => new AppSpecProblem.MissingField(p, r, name));
        return null;
    }

    private int? Integer(NanoYamlValue node, string path, int min, int max)
    {
        if (Integer(node, path) is not { } number)
        {
            return null;
        }

        if (number.Value is not { } value || value < min || value > max)
        {
            Add(path, node, (p, r) => new AppSpecProblem.OutOfRange(p, r, number.Text, min, max));
            return null;
        }

        return (int)value;
    }

    // A whole number, with its value when a long holds it, and the text it is written as.
    private (long? Value, string Text)? Integer(NanoYamlValue node, string path)
    {
        if (Scalar(node, path) is not { } scalar)
        {
            return null;
        }

        if (scalar.Type != NanoYamlType.Integer)
        {
            Add(path, node, (p, r) => new AppSpecProblem.NotAWholeNumber(p, r, Text(scalar)));
            return null;
        }

        return (scalar.TryGetInt64(out long value) ? value : null, Text(scalar));
    }

    private string? String(NanoYamlValue node, string path)
    {
        if (Scalar(node, path) is not { } scalar)
        {
            return null;
        }

        if (scalar.Type == NanoYamlType.String)
        {
            return scalar.GetString();
        }

        Add(path, node, (p, r) => new AppSpecProblem.NotAString(p, r, Text(scalar)));
        return null;
    }

    private NanoYamlValue? Scalar(NanoYamlValue node, string path)
    {
        if (!Plain(node, path))
        {
            return null;
        }

        if (!node.IsScalar)
        {
            Add(path, node, (p, r) => new AppSpecProblem.NotASingleValue(p, r));
            return null;
        }

        return node;
    }

    private NanoYamlValue? Mapping(NanoYamlValue node, string path)
    {
        if (!Plain(node, path))
        {
            return null;
        }

        if (node.Type != NanoYamlType.Mapping)
        {
            Add(path, node, (p, r) => new AppSpecProblem.NotAMapping(p, r));
            return null;
        }

        return node;
    }

    // Anchors and aliases could make a small file stand for a large one, and tags could change what a value is.
    private bool Plain(NanoYamlValue node, string path)
    {
        if (node.Type == NanoYamlType.Alias)
        {
            Add(path, node, (p, r) => new AppSpecProblem.AnchorOrAlias(p, r));
            return false;
        }

        if (node.Anchor is { } anchor)
        {
            int start = node.AnchorStart;
            Add(path, Range(start, start + 1 + anchor.Length), (p, r) => new AppSpecProblem.AnchorOrAlias(p, r));
            return false;
        }

        // The non-specific tag ! makes a scalar a string, so it is a tag too.
        if (node.Tag is { } tag)
        {
            int start = node.TagStart;
            Add(path, Range(start, start + tag.Length), (p, r) => new AppSpecProblem.Tag(p, r));
            return false;
        }

        return true;
    }

    // What a scalar says: the text of a string, and anything else as the file writes it.
    private static string Text(NanoYamlValue scalar) => scalar.TryGetString(out string text) ? text : scalar.ToString();

    // A problem with what a node says is at the node. A mapping that lacks or combines fields is the node of a
    // problem with its fields, since a field that is not there has no place of its own.
    private void Add(string path, NanoYamlValue at, Func<string, TextRange?, AppSpecProblem> problem) =>
        Add(path, Range(at.Start, at.End), problem);

    private void Add(string path, TextRange? range, Func<string, TextRange?, AppSpecProblem> problem) =>
        _problems.Add(problem(Display(path), range));

    private TextRange Range(int start, int end)
    {
        if (!_lines.HasText)
        {
            _lines = new TextLines(_text);
        }

        return _lines.Range(start, end);
    }

    private static string Display(string path) => path.Length == 0 ? "/" : path;
}
