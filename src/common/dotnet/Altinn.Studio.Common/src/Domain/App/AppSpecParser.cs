using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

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

    // Deeper than any valid file. The YAML library builds its tree by recursion, so a deeper file could use up the stack.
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
        // YAML allows a byte order mark at the start, which the YAML library would read as part of the first key.
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text.Substring(1);
        }

        var parser = new AppSpecParser();
        AppSpec? spec = parser.Document(text);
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

    private AppSpec? Document(string text)
    {
        var stream = new YamlStream();
        try
        {
            if (TooDeep(text) is { } mark)
            {
                Add("/", p => new AppSpecProblem.TooDeep(p, (int)mark.Line, (int)mark.Column, MaxDepth));
                return null;
            }

            using var reader = new StringReader(text);
            stream.Load(reader);
        }
        catch (YamlException e)
        {
            Add("/", p => new AppSpecProblem.NotYaml(p, (int)e.Start.Line, (int)e.Start.Column, e.Message));
            return null;
        }

        if (stream.Documents.Count == 1)
        {
            return Root(stream.Documents[0].RootNode);
        }

        int count = stream.Documents.Count;
        Add("/", p => count == 0 ? new AppSpecProblem.Empty(p) : new AppSpecProblem.SeveralDocuments(p, count));
        return null;
    }

    // Where the file first nests mappings and lists deeper than MaxDepth, or null when it does not. The parser gives
    // events one at a time, without recursion.
    private static Mark? TooDeep(string text)
    {
        using var reader = new StringReader(text);
        var parser = new Parser(reader);
        int depth = 0;
        while (parser.MoveNext())
        {
            switch (parser.Current)
            {
                case YamlDotNet.Core.Events.MappingStart or YamlDotNet.Core.Events.SequenceStart:
                    if (++depth > MaxDepth)
                    {
                        return parser.Current.Start;
                    }

                    break;
                case YamlDotNet.Core.Events.MappingEnd or YamlDotNet.Core.Events.SequenceEnd:
                    depth--;
                    break;
            }
        }

        return null;
    }

    private AppSpec? Root(YamlNode node)
    {
        if (Mapping(node, string.Empty) is not { } root)
        {
            return null;
        }

        Dictionary<string, YamlNode> fields = Fields(root, string.Empty, "apiVersion", "kind", "spec");
        Constant(fields, string.Empty, "apiVersion", AppSpec.ApiVersion);
        Constant(fields, string.Empty, "kind", AppSpec.Kind);
        if (!fields.TryGetValue("spec", out YamlNode? specNode))
        {
            return Spec(null);
        }

        return Mapping(specNode, "/spec") is { } spec ? Spec(spec) : null;
    }

    private AppSpec? Spec(YamlMappingNode? node)
    {
        const string path = "/spec";
        Dictionary<string, YamlNode> fields = node is null
            ? []
            : Fields(node, path, RuntimeVersionField, ScalingField, SecretsField, EnvironmentsField);

        RuntimeVersion? runtimeVersion = null;
        if (fields.TryGetValue(RuntimeVersionField, out YamlNode? versionNode))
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
        List<EnvironmentSettings>? environments = fields.TryGetValue(EnvironmentsField, out YamlNode? environmentsNode)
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

    private List<EnvironmentSettings>? Environments(YamlNode node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        var environments = new List<EnvironmentSettings>();
        bool valid = true;
        foreach (KeyValuePair<YamlNode, YamlNode> entry in mapping.Children)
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

    private DeploymentSettings? Settings(Dictionary<string, YamlNode> fields, string path)
    {
        bool valid = true;
        var scaling = new Scaling(null, null);
        if (fields.TryGetValue(ScalingField, out YamlNode? scalingNode))
        {
            Scaling? parsed = ScalingOf(scalingNode, $"{path}/{ScalingField}");
            valid &= parsed is not null;
            scaling = parsed ?? scaling;
        }

        SecretAccess? secrets = null;
        if (fields.TryGetValue(SecretsField, out YamlNode? secretsNode))
        {
            secrets = Secrets(secretsNode, $"{path}/{SecretsField}");
            valid &= secrets is not null;
        }

        return valid ? new DeploymentSettings(scaling, secrets) : null;
    }

    private Scaling? ScalingOf(YamlNode node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, YamlNode> fields = Fields(mapping, path, Horizontal, Vertical);
        if (fields.Count == 0)
        {
            Add(path, p => new AppSpecProblem.NoneSet(p, [Horizontal, Vertical]));
            return null;
        }

        HorizontalScaling? horizontal = fields.TryGetValue(Horizontal, out YamlNode? horizontalNode)
            ? HorizontalOf(horizontalNode, $"{path}/{Horizontal}")
            : null;
        VerticalScaling? vertical = fields.TryGetValue(Vertical, out YamlNode? verticalNode)
            ? VerticalOf(verticalNode, $"{path}/{Vertical}")
            : null;
        bool valid =
            (horizontalNode is null || horizontal is not null) && (verticalNode is null || vertical is not null);
        return valid ? new Scaling(horizontal, vertical) : null;
    }

    private HorizontalScaling? HorizontalOf(YamlNode node, string path)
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
            Dictionary<string, YamlNode> fixedFields = Fields(mapping, variantPath, "replicas");
            int? replicas = Required(fixedFields, variantPath, "replicas", 0, HorizontalScaling.MaxReplicas);
            return replicas is { } count ? new HorizontalScaling.Fixed(count) : null;
        }

        if (name == Single)
        {
            // It has no fields yet, so each one is a field it does not know.
            if (mapping.Children.Count == 0)
            {
                return new HorizontalScaling.SingleInstance();
            }

            Fields(mapping, variantPath);
            return null;
        }

        Dictionary<string, YamlNode> fields = Fields(mapping, variantPath, "min", "max", "cpuUtilization");
        int? min = Required(fields, variantPath, "min", 1, HorizontalScaling.MaxReplicas);
        int? max = Required(fields, variantPath, "max", 1, HorizontalScaling.MaxReplicas);
        int? cpuUtilization = fields.TryGetValue("cpuUtilization", out YamlNode? cpuNode)
            ? Integer(cpuNode, $"{variantPath}/cpuUtilization", 1, HorizontalScaling.MaxCpuUtilization)
            : null;
        if (min is not { } fewest || max is not { } most || (cpuNode is not null && cpuUtilization is null))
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

    private VerticalScaling.Fixed? VerticalOf(YamlNode node, string path)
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

        Dictionary<string, YamlNode> fields = Fields(mapping, variantPath, Requests, Limits);
        if (fields.Count == 0)
        {
            Add(variantPath, p => new AppSpecProblem.NoneSet(p, [Requests, Limits]));
            return null;
        }

        ComputeResources? requests = fields.TryGetValue(Requests, out YamlNode? requestsNode)
            ? Resources(requestsNode, $"{variantPath}/{Requests}")
            : null;
        ComputeResources? limits = fields.TryGetValue(Limits, out YamlNode? limitsNode)
            ? Resources(limitsNode, $"{variantPath}/{Limits}")
            : null;
        if ((requestsNode is not null && requests is null) || (limitsNode is not null && limits is null))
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

    private ComputeResources? Resources(YamlNode node, string path)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, YamlNode> fields = Fields(mapping, path, "cpu", "memory");
        if (fields.Count == 0)
        {
            Add(path, p => new AppSpecProblem.NoneSet(p, ["cpu", "memory"]));
            return null;
        }

        CpuQuantity? cpu = null;
        if (fields.TryGetValue("cpu", out YamlNode? cpuNode))
        {
            // An amount of CPU can be a number too, such as 0.5.
            string cpuPath = $"{path}/cpu";
            if (Scalar(cpuNode, cpuPath) is { } scalar)
            {
                if (scalar.Type is not (ScalarType.String or ScalarType.Integer or ScalarType.Float))
                {
                    Add(cpuPath, p => new AppSpecProblem.NotAStringOrNumber(p, scalar.Text));
                    return null;
                }

                if (!CpuQuantity.TryParse(scalar.Text, out cpu))
                {
                    Add(cpuPath, p => new AppSpecProblem.NotACpuQuantity(p, scalar.Text));
                    return null;
                }
            }
            else
            {
                return null;
            }
        }

        MemoryQuantity? memory = null;
        if (fields.TryGetValue("memory", out YamlNode? memoryNode))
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

    private SecretAccess? Secrets(YamlNode node, string path)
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

            if (scalar.Type != ScalarType.Boolean)
            {
                Add(variantPath, p => new AppSpecProblem.NotABoolean(p, scalar.Text));
                return null;
            }

            if (scalar.Text.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                return new SecretAccess.All();
            }

            Add(variantPath, p => new AppSpecProblem.AllIsFalse(p));
            return null;
        }

        if (value is not YamlSequenceNode sequence)
        {
            Add(variantPath, p => new AppSpecProblem.NotAList(p));
            return null;
        }

        if (!Plain(value, variantPath))
        {
            return null;
        }

        var names = new List<string>();
        bool valid = true;
        for (int i = 0; i < sequence.Children.Count; i++)
        {
            string itemPath = $"{variantPath}/{i.ToString(CultureInfo.InvariantCulture)}";
            if (String(sequence.Children[i], itemPath) is not { } secret)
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
    private (string Name, YamlNode Value)? Variant(YamlNode node, string path, params string[] variants)
    {
        if (Mapping(node, path) is not { } mapping)
        {
            return null;
        }

        Dictionary<string, YamlNode> fields = Fields(mapping, path, variants);
        if (fields.Count == 1 && fields.Count == mapping.Children.Count)
        {
            KeyValuePair<string, YamlNode> only = fields.Single();
            return (only.Key, only.Value);
        }

        if (fields.Count != 1)
        {
            Add(path, p => new AppSpecProblem.NotOneOf(p, [.. variants]));
        }

        return null;
    }

    private Dictionary<string, YamlNode> Fields(YamlMappingNode mapping, string path, params string[] known)
    {
        var fields = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
        foreach (KeyValuePair<YamlNode, YamlNode> entry in mapping.Children)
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

    private string? Key(YamlNode node, string path)
    {
        if (node is YamlScalarNode scalar && Plain(node, path) && Resolve(scalar).Type == ScalarType.String)
        {
            return scalar.Value;
        }

        Add(path, p => new AppSpecProblem.KeyNotAString(p));
        return null;
    }

    private void Constant(Dictionary<string, YamlNode> fields, string path, string name, string expected)
    {
        string fieldPath = $"{path}/{name}";
        if (!fields.TryGetValue(name, out YamlNode? node))
        {
            Add(fieldPath, p => new AppSpecProblem.MissingConstant(p, name, expected));
        }
        else if (String(node, fieldPath) is { } value && value != expected)
        {
            Add(fieldPath, p => new AppSpecProblem.NotTheConstant(p, name, expected, value));
        }
    }

    private int? Required(Dictionary<string, YamlNode> fields, string path, string name, int min, int max)
    {
        if (fields.TryGetValue(name, out YamlNode? node))
        {
            return Integer(node, $"{path}/{name}", min, max);
        }

        Add(path + "/" + name, p => new AppSpecProblem.MissingField(p, name));
        return null;
    }

    private int? Integer(YamlNode node, string path, int min, int max)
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
    private (long? Value, string Text)? Integer(YamlNode node, string path)
    {
        if (Scalar(node, path) is not { } scalar)
        {
            return null;
        }

        if (scalar.Type != ScalarType.Integer)
        {
            Add(path, p => new AppSpecProblem.NotAWholeNumber(p, scalar.Text));
            return null;
        }

        return (ParseInteger(scalar.Text), scalar.Text);
    }

    private string? String(YamlNode node, string path)
    {
        if (Scalar(node, path) is not { } scalar)
        {
            return null;
        }

        if (scalar.Type == ScalarType.String)
        {
            return scalar.Text;
        }

        Add(path, p => new AppSpecProblem.NotAString(p, scalar.Text));
        return null;
    }

    private (string Text, ScalarType Type)? Scalar(YamlNode node, string path)
    {
        if (node is not YamlScalarNode scalar)
        {
            Add(path, p => new AppSpecProblem.NotASingleValue(p));
            return null;
        }

        return Plain(node, path) ? Resolve(scalar) : null;
    }

    private YamlMappingNode? Mapping(YamlNode node, string path)
    {
        if (node is not YamlMappingNode mapping)
        {
            Add(path, p => new AppSpecProblem.NotAMapping(p));
            return null;
        }

        return Plain(node, path) ? mapping : null;
    }

    // Anchors and aliases could make a small file stand for a large one, and tags could change what a value is.
    private bool Plain(YamlNode node, string path)
    {
        if (!node.Anchor.IsEmpty)
        {
            Add(path, p => new AppSpecProblem.AnchorOrAlias(p));
            return false;
        }

        // The non-specific tag ! makes a scalar a string, so it is a tag too.
        if (!node.Tag.IsEmpty)
        {
            Add(path, p => new AppSpecProblem.Tag(p));
            return false;
        }

        return true;
    }

    // What a scalar is by the YAML 1.2 core schema. A quoted scalar is always a string.
    private static (string Text, ScalarType Type) Resolve(YamlScalarNode scalar)
    {
        string text = scalar.Value ?? string.Empty;
        if (scalar.Style is not (ScalarStyle.Plain or ScalarStyle.Any))
        {
            return (text, ScalarType.String);
        }

        ScalarType type = text switch
        {
            "" or "~" or "null" or "Null" or "NULL" => ScalarType.Null,
            "true" or "True" or "TRUE" or "false" or "False" or "FALSE" => ScalarType.Boolean,
            _ when IsInteger(text) => ScalarType.Integer,
            _ when IsFloat(text) => ScalarType.Float,
            _ => ScalarType.String,
        };
        return (text, type);
    }

    // [-+]? [0-9]+, 0o [0-7]+ or 0x [0-9a-fA-F]+, as the YAML 1.2 core schema has them.
    private static bool IsInteger(string text)
    {
        if (text.Length > 2 && text[0] == '0' && text[1] is 'o' or 'x')
        {
            return text.Skip(2).All(c => text[1] == 'o' ? c is >= '0' and <= '7' : Uri.IsHexDigit(c));
        }

        int start = text.Length > 0 && text[0] is '-' or '+' ? 1 : 0;
        return text.Length > start && text.Skip(start).All(AsciiText.IsDigit);
    }

    private static long? ParseInteger(string text)
    {
        if (text.Length > 2 && text[0] == '0' && text[1] is 'o' or 'x')
        {
            // Convert reads 16 hexadecimal digits as a negative number, so it reads them as unsigned.
            try
            {
                ulong unsigned = Convert.ToUInt64(text.Substring(2), text[1] == 'o' ? 8 : 16);
                return unsigned <= long.MaxValue ? (long)unsigned : null;
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value)
            ? value
            : null;
    }

    // [-+]? ( \. [0-9]+ | [0-9]+ ( \. [0-9]* )? ) ( [eE] [-+]? [0-9]+ )?, and the infinities and NaN.
    private static bool IsFloat(string text)
    {
        if (text is ".inf" or ".Inf" or ".INF" or "+.inf" or "+.Inf" or "+.INF" or "-.inf" or "-.Inf" or "-.INF")
        {
            return true;
        }

        if (text is ".nan" or ".NaN" or ".NAN")
        {
            return true;
        }

        int i = text.Length > 0 && text[0] is '-' or '+' ? 1 : 0;
        int whole = Digits(text, ref i);
        int fraction = 0;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            fraction = Digits(text, ref i);
        }

        if (whole == 0 && fraction == 0)
        {
            return false;
        }

        if (i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            if (i < text.Length && text[i] is '-' or '+')
            {
                i++;
            }

            if (Digits(text, ref i) == 0)
            {
                return false;
            }
        }

        return i == text.Length;
    }

    private static int Digits(string text, ref int i)
    {
        int start = i;
        while (i < text.Length && AsciiText.IsDigit(text[i]))
        {
            i++;
        }

        return i - start;
    }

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

    private enum ScalarType
    {
        Null,
        Boolean,
        Integer,
        Float,
        String,
    }
}
