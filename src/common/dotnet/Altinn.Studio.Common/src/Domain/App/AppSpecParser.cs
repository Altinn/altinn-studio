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
    private const string RuntimeVersionField = "runtimeVersion";
    private const string EnvironmentsField = "environments";
    private const string Requests = "requests";
    private const string Limits = "limits";

    // Deeper than any valid file, to keep nesting bounded.
    private const int MaxDepth = 32;

    // The build gets the record in one environment variable and writes it in one argument, and Linux takes at most
    // 128 KiB for either. No valid file is near this.
    private const int MaxRecordKibibytes = 32;

    private readonly List<AppSpecProblem> _problems = [];

    private AppSpecParser() { }

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static AppSpecFile.Present Read(ReadOnlyMemory<byte> content)
    {
        string text;
        try
        {
            text = _utf8.GetString(content.ToArray());
        }
        catch (DecoderFallbackException)
        {
            return AppSpecFile.Present.Invalid.Of(new AppSpecProblem.NotUtf8("/"));
        }

        return Read(text);
    }

    public static AppSpecFile.Present Read(string text)
    {
        // The spec is built from the reader's values before the reader goes.
        using var reader = new NanoYamlReader(maxDepth: MaxDepth);
        var parser = new AppSpecParser();
        AppSpec? spec = parser.Document(reader, text);
        if (parser._problems.Count > 0)
        {
            return new AppSpecFile.Present.Invalid(parser._problems[0], parser._problems.Skip(1));
        }

        if (spec is null)
        {
            throw new InvalidOperationException("The parser gave neither a spec nor a problem.");
        }

        return Encoding.UTF8.GetByteCount(spec.Record()) > MaxRecordKibibytes * 1024
            ? AppSpecFile.Present.Invalid.Of(new AppSpecProblem.RecordTooLarge("/", MaxRecordKibibytes))
            : new AppSpecFile.Present.Valid(spec);
    }

    private AppSpec? Document(NanoYamlReader reader, string text)
    {
        if (!reader.TryRead(text, out NanoYamlValue root, out NanoReadError error))
        {
            Add(
                "/",
                p =>
                    error.Kind == NanoReadErrorKind.DepthExceeded
                        ? new AppSpecProblem.TooDeep(p, error.Line, error.Column, MaxDepth)
                        : new AppSpecProblem.NotYaml(p, error.Line, error.Column, error.ToString())
            );
            return null;
        }

        int count = reader.DocumentCount;
        if (count == 1)
        {
            return Root(root);
        }

        Add("/", p => count == 0 ? new AppSpecProblem.Empty(p) : new AppSpecProblem.SeveralDocuments(p, count));
        return null;
    }

    private AppSpec? Root(NanoYamlValue node)
    {
        if (Mapping(node, string.Empty) is not { } root)
        {
            return null;
        }

        Dictionary<string, NanoYamlValue> fields = Fields(root, string.Empty, "apiVersion", "kind", "spec");
        Constant(fields, string.Empty, "apiVersion", AppSpec.ApiVersion);
        Constant(fields, string.Empty, "kind", AppSpec.Kind);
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
            ? Fields(present, path, RuntimeVersionField, ScalingField, SecretsField, EnvironmentsField)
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
                    Add(versionPath, p => new AppSpecProblem.NotARuntimeVersion(p, number.Text, RuntimeVersion.First));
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
        bool valid = true;
        foreach (NanoYamlProperty entry in mapping.EnumerateObject())
        {
            if (Key(entry.Key, path) is not { } name)
            {
                valid = false;
                continue;
            }

            string environmentPath = $"{path}/{Escape(name)}";
            // The runtime calls production prod, but the file uses the name that Designer and the values files use.
            if (name == "prod" || !RuntimeEnvironment.TryParse(name, out RuntimeEnvironment environment))
            {
                valid = false;
                Add(environmentPath, p => new AppSpecProblem.UnknownEnvironment(p, name));
                continue;
            }

            if (Mapping(entry.Value, environmentPath) is not { } environmentNode)
            {
                valid = false;
                continue;
            }

            DeploymentSettings? settings = Settings(
                Fields(environmentNode, environmentPath, ScalingField, SecretsField),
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

        return valid ? new DeploymentSettings(scaling, secrets) : null;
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
            Add(path, p => new AppSpecProblem.NoneSet(p, [Horizontal, Vertical]));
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
            int? replicas = Required(fixedFields, variantPath, "replicas", 0, HorizontalScaling.MaxReplicas);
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

        Dictionary<string, NanoYamlValue> fields = Fields(mapping, variantPath, "min", "max", "cpuUtilization");
        int? min = Required(fields, variantPath, "min", 1, HorizontalScaling.MaxReplicas);
        int? max = Required(fields, variantPath, "max", 1, HorizontalScaling.MaxReplicas);
        bool hasCpu = fields.TryGetValue("cpuUtilization", out NanoYamlValue cpuNode);
        int? cpuUtilization = hasCpu
            ? Integer(cpuNode, $"{variantPath}/cpuUtilization", 1, HorizontalScaling.MaxCpuUtilization)
            : null;
        if (min is not { } fewest || max is not { } most || (hasCpu && cpuUtilization is null))
        {
            return null;
        }

        if (fewest > most)
        {
            Add(variantPath, p => new AppSpecProblem.MinAboveMax(p, fewest, most));
            return null;
        }

        return new HorizontalScaling.Autoscaling(fewest, most, cpuUtilization);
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
            Add(variantPath, p => new AppSpecProblem.NoneSet(p, [Requests, Limits]));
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
            Add(variantPath, p => new AppSpecProblem.CpuRequestAboveLimit(p, cpuRequest.Value, cpuLimit.Value));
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
                p => new AppSpecProblem.MemoryRequestAboveLimit(p, memoryRequest.Value, memoryLimit.Value)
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
            Add(path, p => new AppSpecProblem.NoneSet(p, ["cpu", "memory"]));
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
                    Add(cpuPath, p => new AppSpecProblem.NotAStringOrNumber(p, scalarText));
                    return null;
                }

                if (!CpuQuantity.TryParse(scalarText, out cpu))
                {
                    Add(cpuPath, p => new AppSpecProblem.NotACpuQuantity(p, scalarText));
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
                Add(memoryPath, p => new AppSpecProblem.NotAMemoryQuantity(p, text));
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
                Add(variantPath, p => new AppSpecProblem.NotABoolean(p, Text(scalar)));
                return null;
            }

            if (all)
            {
                return new SecretAccess.All();
            }

            Add(variantPath, p => new AppSpecProblem.AllIsFalse(p));
            return null;
        }

        if (!Plain(value, variantPath))
        {
            return null;
        }

        if (value.Type != NanoYamlType.Sequence)
        {
            Add(variantPath, p => new AppSpecProblem.NotAList(p));
            return null;
        }

        var names = new List<string>();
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
                Add(itemPath, p => new AppSpecProblem.NotASecretName(p, secret));
            }
            else if (names.Contains(secret, StringComparer.Ordinal))
            {
                valid = false;
                Add(itemPath, p => new AppSpecProblem.DuplicateSecretName(p, secret));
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
            Add(path, p => new AppSpecProblem.NotOneOf(p, [.. variants]));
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

            if (Array.IndexOf(known, name) < 0)
            {
                Add($"{path}/{Escape(name)}", p => new AppSpecProblem.UnknownField(p, name, [.. known]));
                continue;
            }

            fields[name] = entry.Value;
        }

        return fields;
    }

    private string? Key(NanoYamlValue node, string path)
    {
        if (node.IsScalar && Plain(node, path) && node.Type == NanoYamlType.String)
        {
            return node.GetString();
        }

        Add(path, p => new AppSpecProblem.KeyNotAString(p));
        return null;
    }

    private void Constant(Dictionary<string, NanoYamlValue> fields, string path, string name, string expected)
    {
        string fieldPath = $"{path}/{name}";
        if (!fields.TryGetValue(name, out NanoYamlValue node))
        {
            Add(fieldPath, p => new AppSpecProblem.MissingConstant(p, name, expected));
        }
        else if (String(node, fieldPath) is { } value && value != expected)
        {
            Add(fieldPath, p => new AppSpecProblem.NotTheConstant(p, name, expected, value));
        }
    }

    private int? Required(Dictionary<string, NanoYamlValue> fields, string path, string name, int min, int max)
    {
        if (fields.TryGetValue(name, out NanoYamlValue node))
        {
            return Integer(node, $"{path}/{name}", min, max);
        }

        Add(path + "/" + name, p => new AppSpecProblem.MissingField(p, name));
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
            Add(path, p => new AppSpecProblem.OutOfRange(p, number.Text, min, max));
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
            Add(path, p => new AppSpecProblem.NotAWholeNumber(p, Text(scalar)));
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

        Add(path, p => new AppSpecProblem.NotAString(p, Text(scalar)));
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
            Add(path, p => new AppSpecProblem.NotASingleValue(p));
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
            Add(path, p => new AppSpecProblem.NotAMapping(p));
            return null;
        }

        return node;
    }

    // Anchors and aliases could make a small file stand for a large one, and tags could change what a value is.
    private bool Plain(NanoYamlValue node, string path)
    {
        if (node.Type == NanoYamlType.Alias || node.HasAnchor)
        {
            Add(path, p => new AppSpecProblem.AnchorOrAlias(p));
            return false;
        }

        // The non-specific tag ! makes a scalar a string, so it is a tag too.
        if (node.HasTag)
        {
            Add(path, p => new AppSpecProblem.Tag(p));
            return false;
        }

        return true;
    }

    // What a scalar says: the text of a string, and anything else as the file writes it.
    private static string Text(NanoYamlValue scalar) => scalar.TryGetString(out string text) ? text : scalar.ToString();

    private void Add(string path, Func<string, AppSpecProblem> problem) => _problems.Add(problem(Display(path)));

    private static string Display(string path) => path.Length == 0 ? "/" : path;

    // A JSON pointer escapes ~ and / in a name.
    private static string Escape(string name) =>
        string.Concat(
            name.Select(c =>
                c switch
                {
                    '~' => "~0",
                    '/' => "~1",
                    _ => c.ToString(),
                }
            )
        );
}
