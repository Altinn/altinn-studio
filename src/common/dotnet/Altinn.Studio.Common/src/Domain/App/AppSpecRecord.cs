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

        Settings(writer, spec.Settings);
        if (spec.Environments.Count > 0)
        {
            writer.WriteStartObject("environments");
            foreach (EnvironmentSettings environment in spec.Environments)
            {
                writer.WriteStartObject(environment.Environment.RegistryName);
                Settings(
                    writer,
                    new DeploymentSettings(
                        new Scaling(environment.Horizontal, environment.Vertical),
                        environment.Secrets
                    )
                    {
                        Identity = environment.Identity,
                        Routes = environment.Routes,
                        HealthChecks = environment.HealthChecks,
                        Shutdown = environment.Shutdown,
                        Network = environment.Network,
                    }
                );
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
        Settings(writer, settings);
        writer.WriteEndObject();

        return writer.ToString();
    }

    private static void Settings(NanoJsonWriter writer, DeploymentSettings settings)
    {
        HorizontalScaling? horizontal = settings.Scaling.Horizontal;
        VerticalScaling? vertical = settings.Scaling.Vertical;
        if (horizontal is not null || vertical is not null)
        {
            writer.WriteStartObject("scaling");
            Horizontal(writer, horizontal);
            Vertical(writer, vertical);
            writer.WriteEndObject();
        }

        switch (settings.Secrets)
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

        if (settings.Identity is WorkloadIdentity.Azure azure)
        {
            writer.WriteStartObject("identity");
            writer.WriteStartObject("azure");
            writer.WriteString("clientId", azure.ClientId);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        if (settings.Routes is { } routes)
        {
            writer.WriteStartObject("routes");
            Strings(writer, "hostNames", routes.HostNames);
            Strings(writer, "paths", routes.Paths);
            writer.WriteEndObject();
        }

        if (settings.HealthChecks is { } checks)
        {
            writer.WriteStartObject("healthChecks");
            Timing(writer, "startup", checks.Startup);
            Timing(writer, "readiness", checks.Readiness);
            Timing(writer, "liveness", checks.Liveness);
            writer.WriteEndObject();
        }

        if (settings.Shutdown is { } shutdown)
        {
            writer.WriteStartObject("shutdown");
            writer.WriteNumber("gracePeriodSeconds", shutdown.GracePeriodSeconds);
            writer.WriteEndObject();
        }

        if (settings.Network is { } network)
        {
            writer.WriteStartObject("network");
            writer.WriteNumber("connectTimeoutSeconds", network.ConnectTimeoutSeconds);
            writer.WriteEndObject();
        }
    }

    // A list that is written also when it is empty, which says there are none, unlike a list that is left out.
    private static void Strings(NanoJsonWriter writer, string name, ValueList<string> values)
    {
        writer.WriteStartArray(name);
        foreach (string value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    private static void Timing(NanoJsonWriter writer, string name, HealthCheckTiming? timing)
    {
        if (timing is null)
        {
            return;
        }

        writer.WriteStartObject(name);
        Number(writer, "intervalSeconds", timing.IntervalSeconds);
        Number(writer, "timeoutSeconds", timing.TimeoutSeconds);
        Number(writer, "failures", timing.Failures);
        writer.WriteEndObject();
    }

    private static void Pace(NanoJsonWriter writer, string name, ScalingPace? pace)
    {
        if (pace is null)
        {
            return;
        }

        writer.WriteStartObject(name);
        Number(writer, "waitSeconds", pace.WaitSeconds);
        if (pace.Rate is { } rate)
        {
            writer.WriteStartObject("rate");
            writer.WriteNumber("replicas", rate.Replicas);
            writer.WriteNumber("periodSeconds", rate.PeriodSeconds);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void Number(NanoJsonWriter writer, string name, int? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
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
                Number(writer, "cpuUtilization", autoscaling.CpuUtilization);
                Number(writer, "memoryUtilization", autoscaling.MemoryUtilization);
                Pace(writer, "scaleUp", autoscaling.ScaleUp);
                Pace(writer, "scaleDown", autoscaling.ScaleDown);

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
