using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

// Writes the record of an AppSpec. The files in src/common/app-contract/testdata/app-yaml/valid show it for each
// example.
internal static class AppSpecRecord
{
    /// <summary>Writes the record without spaces or line breaks.</summary>
    public static string Write(AppSpec spec)
    {
        var writer = new NanoJsonWriter();
        writer.WriteStartObject();
        writer.WriteString("apiVersion", AppSpec.ApiVersion);
        writer.WriteString("kind", AppSpec.Kind);
        writer.WriteStartObject("spec");
        if (spec.RuntimeVersion is { } version)
        {
            writer.WriteNumber("runtimeVersion", version.Number);
        }

        Settings(writer, spec.Settings.Scaling.Horizontal, spec.Settings.Scaling.Vertical, spec.Settings.Secrets);
        if (spec.Environments.Count > 0)
        {
            writer.WriteStartObject("environments");
            foreach (EnvironmentSettings environment in spec.Environments)
            {
                writer.WriteStartObject(environment.Environment.RegistryName);
                Settings(writer, environment.Horizontal, environment.Vertical, environment.Secrets);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();

        return writer.ToString();
    }

    // The settings in one environment, in the form the record has them, for the tests to compare with the fixtures.
    // It is never written on an image.
    internal static string WriteSettings(DeploymentSettings settings)
    {
        var writer = new NanoJsonWriter();
        writer.WriteStartObject();
        Settings(writer, settings.Scaling.Horizontal, settings.Scaling.Vertical, settings.Secrets);
        writer.WriteEndObject();

        return writer.ToString();
    }

    private static void Settings(
        NanoJsonWriter writer,
        HorizontalScaling? horizontal,
        VerticalScaling? vertical,
        SecretAccess? secrets
    )
    {
        if (horizontal is not null || vertical is not null)
        {
            writer.WriteStartObject("scaling");
            Horizontal(writer, horizontal);
            Vertical(writer, vertical);
            writer.WriteEndObject();
        }

        switch (secrets)
        {
            case SecretAccess.None:
                writer.WriteStartObject("secrets");
                writer.WriteStartArray("names");
                writer.WriteEndArray();
                writer.WriteEndObject();
                break;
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

    private static void Horizontal(NanoJsonWriter writer, HorizontalScaling? horizontal)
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

    private static void Vertical(NanoJsonWriter writer, VerticalScaling? vertical)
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

    private static void Resources(NanoJsonWriter writer, string name, ComputeResources? resources)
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
