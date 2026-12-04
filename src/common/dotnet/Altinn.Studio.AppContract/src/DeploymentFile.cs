using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;
using Json.Schema;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Altinn.Studio.AppContract;

/// <summary><c>deployment/app.yaml</c>, which tells the runtime what the app needs.</summary>
internal sealed partial record DeploymentFile(JsonObject Content, RuntimeVersion? DeclaredRuntimeVersion)
{
    /// <summary>Where the file is in the app's repository.</summary>
    public const string Path = "deployment/app.yaml";

    /// <summary>The name of the embedded schema the file has to follow.</summary>
    public const string SchemaResourceName = "app.schema.json";

    private static readonly string _schemaText = AppContractFile.ReadResource(SchemaResourceName);

    /// <summary>
    /// Reads the file, and checks it against the schema in the contract file and the rules a schema cannot hold.
    /// </summary>
    /// <returns>The file, or the errors that make it invalid, each with where in the file it is.</returns>
    public static DeploymentFileResult Read(string yaml)
    {
        JsonNode? content;
        try
        {
            content = YamlJson.Convert(yaml);
        }
        catch (YamlException ex)
        {
            return new DeploymentFileResult.Invalid([$"line {ex.Start.Line}: {ex.Message}"]);
        }
        catch (InvalidDataException ex)
        {
            return new DeploymentFileResult.Invalid([ex.Message]);
        }

        var errors = new List<string>();
        // A schema builds what it evaluates with on first use, which is not safe to share between threads.
        EvaluationResults results = JsonSchema
            .FromText(_schemaText)
            .Evaluate(content, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (!results.IsValid)
        {
            errors.AddRange(SchemaErrors(results));
        }

        if (content is not JsonObject file)
        {
            return new DeploymentFileResult.Invalid(errors.Count > 0 ? errors : ["The file is not a mapping."]);
        }

        errors.AddRange(ScalingErrors(file));
        if (errors.Count > 0)
        {
            return new DeploymentFileResult.Invalid([.. errors.Distinct(StringComparer.Ordinal)]);
        }

        RuntimeVersion? declared = null;
        if (
            file["spec"]?["runtimeVersion"] is JsonValue value
            && Common.Domain.App.RuntimeVersion.TryCreate(value.GetValue<long>(), out RuntimeVersion version)
        )
        {
            declared = version;
        }

        return new DeploymentFileResult.Valid(new DeploymentFile(file, declared));
    }

    private static IEnumerable<string> SchemaErrors(EvaluationResults results)
    {
        foreach (EvaluationResults detail in results.Details)
        {
            if (detail.Errors is null)
            {
                continue;
            }

            string location = detail.InstanceLocation.ToString();
            bool notAField = detail
                .EvaluationPath.ToString()
                .EndsWith("/additionalProperties", StringComparison.Ordinal);
            foreach (KeyValuePair<string, string> error in detail.Errors)
            {
                yield return $"{(location.Length == 0 ? "/" : location)}: {(notAField ? NotAField : error.Value)}";
            }
        }
    }

    // The schema rejects every field it does not list, which includes the ones Team Altinn Studio owns.
    private const string NotAField =
        "is not a field of deployment/app.yaml. The file holds only what the app controls, and the runtime sets "
        + "everything else, such as the image, probes, volumes and service accounts.";

    // A schema cannot compare two values, so the order of min and max is checked here.
    private static IEnumerable<string> ScalingErrors(JsonObject file)
    {
        if (file["spec"] is not JsonObject spec)
        {
            yield break;
        }

        var scopes = new List<(string Path, JsonNode? Fields)> { ("/spec", spec) };
        if (spec["environments"] is JsonObject environments)
        {
            scopes.AddRange(environments.Select(e => ($"/spec/environments/{e.Key}", e.Value)));
        }

        foreach ((string path, JsonNode? fields) in scopes)
        {
            if (
                fields?["scaling"]?["autoscaling"] is JsonObject autoscaling
                && autoscaling["min"] is JsonValue min
                && autoscaling["max"] is JsonValue max
                && min.TryGetValue(out long fewest)
                && max.TryGetValue(out long most)
                && fewest > most
            )
            {
                yield return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{path}/scaling/autoscaling: min is {fewest}, which is more than max, {most}."
                );
            }
        }
    }

    /// <summary>Converts YAML to the JSON it stands for, by the YAML 1.2 core schema.</summary>
    private static partial class YamlJson
    {
        // The documents an app could be made to hold are small, so the depth is bounded rather than the size.
        private const int MaxDepth = 32;

        public static JsonNode? Convert(string yaml)
        {
            var stream = new YamlStream();
            using (var reader = new StringReader(yaml))
            {
                stream.Load(reader);
            }

            return stream.Documents.Count switch
            {
                0 => throw new InvalidDataException("The file is empty."),
                1 => Node(stream.Documents[0].RootNode, 0),
                _ => throw new InvalidDataException("The file holds more than one YAML document."),
            };
        }

        private static JsonNode? Node(YamlNode node, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new InvalidDataException($"The file nests deeper than {MaxDepth} levels.");
            }

            switch (node)
            {
                case YamlMappingNode mapping:
                    var obj = new JsonObject();
                    foreach (KeyValuePair<YamlNode, YamlNode> entry in mapping.Children)
                    {
                        if (entry.Key is not YamlScalarNode { Value: { } key })
                        {
                            throw new InvalidDataException($"line {entry.Key.Start.Line}: A key is not a string.");
                        }

                        if (obj.ContainsKey(key))
                        {
                            throw new InvalidDataException($"line {entry.Key.Start.Line}: {key} is there twice.");
                        }

                        obj[key] = Node(entry.Value, depth + 1);
                    }

                    return obj;
                case YamlSequenceNode sequence:
                    var array = new JsonArray();
                    foreach (YamlNode item in sequence.Children)
                    {
                        array.Add(Node(item, depth + 1));
                    }

                    return array;
                case YamlScalarNode scalar:
                    return Scalar(scalar);
                default:
                    throw new InvalidDataException($"line {node.Start.Line}: The file uses an alias.");
            }
        }

        private static JsonValue? Scalar(YamlScalarNode scalar)
        {
            string value = scalar.Value ?? string.Empty;
            if (scalar.Style is not (ScalarStyle.Plain or ScalarStyle.Any) || !scalar.Tag.IsEmpty)
            {
                return JsonValue.Create(value);
            }

            return value switch
            {
                "" or "~" or "null" or "Null" or "NULL" => null,
                "true" or "True" or "TRUE" => JsonValue.Create(true),
                "false" or "False" or "FALSE" => JsonValue.Create(false),
                _ when Integer().IsMatch(value)
                        && long.TryParse(
                            value,
                            NumberStyles.AllowLeadingSign,
                            CultureInfo.InvariantCulture,
                            out long number
                        ) => JsonValue.Create(number),
                _ when Float().IsMatch(value)
                        && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double real) =>
                    JsonValue.Create(real),
                _ => JsonValue.Create(value),
            };
        }

        [GeneratedRegex("^[-+]?[0-9]+$", RegexOptions.CultureInvariant)]
        private static partial Regex Integer();

        [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$", RegexOptions.CultureInvariant)]
        private static partial Regex Float();
    }
}

/// <summary>What reading <c>deployment/app.yaml</c> gives.</summary>
internal abstract record DeploymentFileResult
{
    private DeploymentFileResult() { }

    /// <summary>The file follows the schema.</summary>
    internal sealed record Valid(DeploymentFile File) : DeploymentFileResult;

    /// <summary>The file does not follow the schema.</summary>
    internal sealed record Invalid(IReadOnlyList<string> Errors) : DeploymentFileResult;
}
