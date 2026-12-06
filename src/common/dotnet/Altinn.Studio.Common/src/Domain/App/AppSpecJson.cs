using System.IO;
using System.Text;
using System.Text.Json;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// Writes an <see cref="AppSpec"/> as the JSON that Designer records on a release's image, which the deploy and the
/// runtime operator read instead of <c>deployment/app.yaml</c>.
/// </summary>
/// <remarks>
/// It has the file's fields with the values the reader accepted, and leaves out what the file leaves out, so the
/// runtime's defaults apply. Environments are in the order of their names. The files in
/// <c>src/common/app-contract/testdata/app-yaml/valid</c> show it for each example.
/// </remarks>
public static class AppSpecJson
{
    /// <summary>Writes the spec without spaces or line breaks.</summary>
    public static string Write(AppSpec spec)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("apiVersion", AppSpec.ApiVersion);
            writer.WriteString("kind", AppSpec.Kind);
            writer.WriteStartObject("spec");
            if (spec.RuntimeVersion is { } version)
            {
                writer.WriteNumber("runtimeVersion", version.Number);
            }

            Settings(writer, spec.Settings);
            if (spec.Environments.Count > 0)
            {
                writer.WriteStartObject("environments");
                foreach (EnvironmentSettings environment in spec.Environments)
                {
                    writer.WriteStartObject(environment.Environment.RegistryName);
                    Settings(writer, environment.Settings);
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Writes the settings in one environment, as <see cref="AppSpec.ForEnvironment"/> gives them, in the form the
    /// spec has them.
    /// </summary>
    public static string WriteSettings(DeploymentSettings settings)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            Settings(writer, settings);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Settings(Utf8JsonWriter writer, DeploymentSettings settings)
    {
        if (settings.Scaling is { Horizontal: not null } or { Vertical: not null })
        {
            writer.WriteStartObject("scaling");
            Horizontal(writer, settings.Scaling.Horizontal);
            Vertical(writer, settings.Scaling.Vertical);
            writer.WriteEndObject();
        }

        switch (settings.Secrets)
        {
            case SecretAccess.Named named:
                writer.WriteStartObject("secrets");
                writer.WriteStartArray("names");
                foreach (string name in named.Names)
                {
                    writer.WriteStringValue(name);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                break;
            case SecretAccess.All:
                writer.WriteStartObject("secrets");
                writer.WriteBoolean("all", true);
                writer.WriteEndObject();
                break;
        }
    }

    private static void Horizontal(Utf8JsonWriter writer, HorizontalScaling? horizontal)
    {
        switch (horizontal)
        {
            case HorizontalScaling.Fixed fixedReplicas:
                writer.WriteStartObject("horizontal");
                writer.WriteStartObject("fixed");
                writer.WriteNumber("replicas", fixedReplicas.Replicas);
                writer.WriteEndObject();
                writer.WriteEndObject();
                break;
            case HorizontalScaling.SingleInstance:
                writer.WriteStartObject("horizontal");
                writer.WriteStartObject("single");
                writer.WriteEndObject();
                writer.WriteEndObject();
                break;
            case HorizontalScaling.Autoscaling autoscaling:
                writer.WriteStartObject("horizontal");
                writer.WriteStartObject("autoscaling");
                writer.WriteNumber("min", autoscaling.Min);
                writer.WriteNumber("max", autoscaling.Max);
                if (autoscaling.CpuUtilization is { } cpuUtilization)
                {
                    writer.WriteNumber("cpuUtilization", cpuUtilization);
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
                break;
        }
    }

    private static void Vertical(Utf8JsonWriter writer, VerticalScaling? vertical)
    {
        if (vertical is not VerticalScaling.Fixed fixedResources)
        {
            return;
        }

        writer.WriteStartObject("vertical");
        writer.WriteStartObject("fixed");
        Resources(writer, "requests", fixedResources.Requests);
        Resources(writer, "limits", fixedResources.Limits);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void Resources(Utf8JsonWriter writer, string name, ComputeResources? resources)
    {
        if (resources is null)
        {
            return;
        }

        writer.WriteStartObject(name);
        if (resources.Cpu is { } cpu)
        {
            writer.WriteString("cpu", cpu.Value);
        }

        if (resources.Memory is { } memory)
        {
            writer.WriteString("memory", memory.Value);
        }

        writer.WriteEndObject();
    }
}
