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
            return AppSpecFile.Present.Invalid.Of(
                new AppSpecProblem("/", AppSpecProblemKind.Syntax, "The file is not UTF-8.")
            );
        }

        return Read(text);
    }

    public static AppSpecFile.Present Read(string text)
    {
        var parser = new AppSpecParser();
        AppSpec? spec = parser.Document(text);
        return parser._problems.Count == 0 && spec is not null
            ? new AppSpecFile.Present.Valid(spec)
            : new AppSpecFile.Present.Invalid([.. parser._problems]);
    }

    private AppSpec? Document(string text)
    {
        var stream = new YamlStream();
        try
        {
            using var reader = new StringReader(text);
            stream.Load(reader);
        }
        catch (Exception e) when (e is YamlException or ArgumentException)
        {
            // A key twice is an ArgumentException from the mapping's dictionary.
            Add("/", AppSpecProblemKind.Syntax, $"The file is not valid YAML: {e.Message}");
            return null;
        }

        if (stream.Documents.Count == 1)
        {
            return Root(stream.Documents[0].RootNode);
        }

        Add(
            "/",
            stream.Documents.Count == 0 ? AppSpecProblemKind.Empty : AppSpecProblemKind.SeveralDocuments,
            stream.Documents.Count == 0 ? "The file is empty." : "The file has more than one YAML document."
        );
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
                if (RuntimeVersion.TryCreate(number, out RuntimeVersion version))
                {
                    runtimeVersion = version;
                }
                else
                {
                    Add(
                        versionPath,
                        AppSpecProblemKind.InvalidValue,
                        $"{number} is not a runtime version. Runtime versions start at {RuntimeVersion.First}."
                    );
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
                Add(
                    environmentPath,
                    AppSpecProblemKind.InvalidValue,
                    $"'{name}' is not an environment. Use production, or a test environment such as tt02."
                );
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

            environments.Add(new EnvironmentSettings(environment, settings));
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
            Add(path, AppSpecProblemKind.MissingField, "Set horizontal, vertical or both.");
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
            Add(variantPath, AppSpecProblemKind.MinAboveMax, $"min is {fewest}, which is more than max, {most}.");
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
            Add(variantPath, AppSpecProblemKind.MissingField, "Set requests, limits or both.");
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
            Add(
                variantPath,
                AppSpecProblemKind.RequestsAboveLimits,
                $"The CPU request, {cpuRequest}, is more than the limit, {cpuLimit}."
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
                AppSpecProblemKind.RequestsAboveLimits,
                $"The memory request, {memoryRequest}, is more than the limit, {memoryLimit}."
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
            Add(path, AppSpecProblemKind.MissingField, "Set cpu, memory or both.");
            return null;
        }

        CpuQuantity? cpu = null;
        if (fields.TryGetValue("cpu", out YamlNode? cpuNode))
        {
            // Kubernetes takes a CPU quantity as a number too, such as 0.5.
            string cpuPath = $"{path}/cpu";
            if (Scalar(cpuNode, cpuPath) is { } scalar)
            {
                if (scalar.Type is not (ScalarType.String or ScalarType.Integer or ScalarType.Float))
                {
                    Add(cpuPath, AppSpecProblemKind.WrongType, "cpu is a string, such as 250m, or a number.");
                    return null;
                }

                if (!CpuQuantity.TryParse(scalar.Text, out cpu))
                {
                    Add(
                        cpuPath,
                        AppSpecProblemKind.InvalidValue,
                        $"'{scalar.Text}' is not an amount of CPU. Write millicores, such as 250m, or cores, such as 1 or 0.5."
                    );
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
                Add(
                    memoryPath,
                    AppSpecProblemKind.InvalidValue,
                    $"'{text}' is not an amount of memory. Write Mi or Gi, such as 512Mi or 1Gi."
                );
                return null;
            }
        }

        return new ComputeResources(cpu, memory);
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
                Add(variantPath, AppSpecProblemKind.WrongType, "all is true or false.");
                return null;
            }

            if (scalar.Text.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                return new SecretAccess.All();
            }

            Add(
                variantPath,
                AppSpecProblemKind.InvalidValue,
                "all can only be true. List the secrets in names instead."
            );
            return null;
        }

        if (value is not YamlSequenceNode sequence || !Plain(value, variantPath))
        {
            Add(variantPath, AppSpecProblemKind.WrongType, "names is a list.");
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
                Add(
                    itemPath,
                    AppSpecProblemKind.InvalidValue,
                    $"'{secret}' is not a secret name. It has 1 to 127 letters, digits and hyphens."
                );
            }
            else if (names.Contains(secret, StringComparer.Ordinal))
            {
                valid = false;
                Add(itemPath, AppSpecProblemKind.DuplicateName, $"{secret} is in the list twice.");
            }
            else
            {
                names.Add(secret);
            }
        }

        return valid ? new SecretAccess.Named([.. names]) : null;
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
            Add(
                path,
                AppSpecProblemKind.NotOneVariant,
                fields.Count == 0 ? $"Set one of {Join(variants)}." : $"Set only one of {Join(variants)}."
            );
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
                string at = path.Length == 0 ? "the top of the file" : path;
                Add(
                    $"{path}/{Escape(name)}",
                    AppSpecProblemKind.UnknownField,
                    known.Length == 0
                        ? $"{name} is not a field at {at}, which has none."
                        : $"{name} is not a field at {at}. The fields there are {Join(known)}."
                );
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

        Add(Display(path), AppSpecProblemKind.Syntax, "A key is not a string.");
        return null;
    }

    private void Constant(Dictionary<string, YamlNode> fields, string path, string name, string expected)
    {
        string fieldPath = $"{path}/{name}";
        if (!fields.TryGetValue(name, out YamlNode? node))
        {
            Add(fieldPath, AppSpecProblemKind.MissingField, $"Set {name} to {expected}.");
        }
        else if (String(node, fieldPath) is { } value && value != expected)
        {
            Add(fieldPath, AppSpecProblemKind.InvalidValue, $"{name} is {expected}, not {value}.");
        }
    }

    private int? Required(Dictionary<string, YamlNode> fields, string path, string name, int min, int max)
    {
        if (fields.TryGetValue(name, out YamlNode? node))
        {
            return Integer(node, $"{path}/{name}", min, max);
        }

        Add(path + "/" + name, AppSpecProblemKind.MissingField, $"Set {name}.");
        return null;
    }

    private int? Integer(YamlNode node, string path, int min, int max)
    {
        if (Integer(node, path) is not { } number)
        {
            return null;
        }

        if (number < min || number > max)
        {
            Add(path, AppSpecProblemKind.InvalidValue, $"{number} is not from {min} to {max}.");
            return null;
        }

        return (int)number;
    }

    private long? Integer(YamlNode node, string path)
    {
        if (Scalar(node, path) is not { } scalar)
        {
            return null;
        }

        if (scalar.Type != ScalarType.Integer || ParseInteger(scalar.Text) is not { } value)
        {
            Add(path, AppSpecProblemKind.WrongType, $"'{scalar.Text}' is not a whole number.");
            return null;
        }

        return value;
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

        Add(path, AppSpecProblemKind.WrongType, $"'{scalar.Text}' is not a string. Quote it to make it one.");
        return null;
    }

    private (string Text, ScalarType Type)? Scalar(YamlNode node, string path)
    {
        if (node is not YamlScalarNode scalar)
        {
            Add(Display(path), AppSpecProblemKind.WrongType, "This is not a single value.");
            return null;
        }

        return Plain(node, path) ? Resolve(scalar) : null;
    }

    private YamlMappingNode? Mapping(YamlNode node, string path)
    {
        if (node is not YamlMappingNode mapping)
        {
            Add(Display(path), AppSpecProblemKind.WrongType, "This is not a mapping of fields.");
            return null;
        }

        return Plain(node, path) ? mapping : null;
    }

    // Anchors and aliases could make a small file stand for a large one, and tags could change what a value is.
    private bool Plain(YamlNode node, string path)
    {
        if (!node.Anchor.IsEmpty)
        {
            Add(Display(path), AppSpecProblemKind.Syntax, "The file uses an anchor or an alias.");
            return false;
        }

        // The non-specific tag ! makes a scalar a string, so it is a tag too.
        if (!node.Tag.IsEmpty)
        {
            Add(Display(path), AppSpecProblemKind.Syntax, "The file uses a tag.");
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
            try
            {
                return Convert.ToInt64(text.Substring(2), text[1] == 'o' ? 8 : 16);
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

    private void Add(string path, AppSpecProblemKind kind, string message) =>
        _problems.Add(new AppSpecProblem(Display(path), kind, message));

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

    private static string Join(string[] names) =>
        names.Length == 1 ? names[0] : string.Join(", ", names.Take(names.Length - 1)) + " and " + names[^1];

    private enum ScalarType
    {
        Null,
        Boolean,
        Integer,
        Float,
        String,
    }
}
