using System;
using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// What an app needs from the runtime, as it says in <c>deployment/app.yaml</c>: how it scales, which shared secrets it
/// reads, how it runs, and for an app that is not a forms app its runtime version.
/// </summary>
/// <remarks>
/// <see cref="AppDescriptionReader"/> creates one from a valid file, and <see cref="Default"/> is the spec of an app
/// without the file, so every value in it is one the runtime can give. Designer writes its <see cref="Record"/> on the
/// release's image, and the deploy reads the record from there.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppSpec
{
    /// <summary>Where the file is in the app's repository.</summary>
    public const string FilePath = AppPaths.Spec;

    /// <summary>The only <c>apiVersion</c> the file has.</summary>
    public const string ApiVersion = "altinn.studio/v1";

    /// <summary>The only <c>kind</c> the file has.</summary>
    public const string Kind = "App";

    internal AppSpec(
        RuntimeVersion? runtimeVersion,
        DeploymentSettings settings,
        ValueList<EnvironmentSettings> environments
    )
    {
        RuntimeVersion = runtimeVersion;
        Settings = settings;
        Environments = environments;
    }

    /// <summary>
    /// The record of the spec: the JSON without spaces or line breaks that Designer writes on the release's image. It
    /// has the file's fields with the values that were accepted, and leaves out what the file leaves out, so the
    /// runtime's defaults apply. Environments are in the order of their names.
    /// </summary>
    public string Record() => AppSpecRecord.Write(this);

    /// <summary>The spec of an app without the file, which gets the runtime's default for everything.</summary>
    public static AppSpec Default { get; } = new(null, new DeploymentSettings(new Scaling(null, null), null), []);

    /// <summary>
    /// The runtime version the file sets. Only an app that is not a forms app may set it, since the version of a forms
    /// app's library implies its own.
    /// </summary>
    public RuntimeVersion? RuntimeVersion { get; }

    /// <summary>The settings for every environment.</summary>
    public DeploymentSettings Settings { get; }

    /// <summary>What each environment sets differently, in the order of the environments' names.</summary>
    public ValueList<EnvironmentSettings> Environments { get; }

    /// <summary>The spec, with the shared secrets the app reads in every environment.</summary>
    public AppSpec WithSecrets(SecretAccess? secrets) =>
        new(RuntimeVersion, Settings with { Secrets = secrets }, Environments);

    /// <summary>
    /// This spec, with each setting it leaves out taken from <paramref name="other"/>, in every environment. Health
    /// checks are taken one check at a time.
    /// </summary>
    public AppSpec AddingFrom(AppSpec other)
    {
        SerializationCompat.ThrowIfNull(other, nameof(other));
        var environments = new List<EnvironmentSettings>();
        foreach (
            RuntimeEnvironment environment in Environments
                .Concat(other.Environments)
                .Select(e => e.Environment)
                .Distinct()
        )
        {
            EnvironmentSettings? mine = Environments.FirstOrDefault(e => e.Environment == environment);
            EnvironmentSettings? theirs = other.Environments.FirstOrDefault(e => e.Environment == environment);
            environments.Add(
                (mine, theirs) switch
                {
                    ({ } kept, { } added) => new EnvironmentSettings(
                        environment,
                        kept.Horizontal ?? added.Horizontal,
                        kept.Vertical ?? added.Vertical,
                        kept.Secrets ?? added.Secrets
                    )
                    {
                        Identity = kept.Identity ?? added.Identity,
                        Routes = kept.Routes ?? added.Routes,
                        HealthChecks = HealthCheckTimings.Merge(added.HealthChecks, kept.HealthChecks),
                        Shutdown = kept.Shutdown ?? added.Shutdown,
                        Network = kept.Network ?? added.Network,
                    },
                    ({ } kept, null) => kept,
                    (null, { } added) => added,
                    _ => throw new InvalidOperationException("An environment is in neither spec."),
                }
            );
        }

        DeploymentSettings settings = new DeploymentSettings(
            new Scaling(
                Settings.Scaling.Horizontal ?? other.Settings.Scaling.Horizontal,
                Settings.Scaling.Vertical ?? other.Settings.Scaling.Vertical
            ),
            Settings.Secrets ?? other.Settings.Secrets
        )
        {
            Identity = Settings.Identity ?? other.Settings.Identity,
            Routes = Settings.Routes ?? other.Settings.Routes,
            HealthChecks = HealthCheckTimings.Merge(other.Settings.HealthChecks, Settings.HealthChecks),
            Shutdown = Settings.Shutdown ?? other.Settings.Shutdown,
            Network = Settings.Network ?? other.Settings.Network,
        };
        return new AppSpec(
            RuntimeVersion ?? other.RuntimeVersion,
            settings,
            [.. environments.OrderBy(e => e.Environment.RegistryName, StringComparer.Ordinal)]
        );
    }

    /// <summary>
    /// The settings in an environment. A setting the environment has replaces the same setting of
    /// <see cref="Settings"/> as a whole.
    /// </summary>
    public DeploymentSettings ForEnvironment(RuntimeEnvironment environment)
    {
        EnvironmentSettings? match = Environments.FirstOrDefault(e => e.Environment == environment);
        if (match is null)
        {
            return Settings;
        }

        return new DeploymentSettings(
            new Scaling(match.Horizontal ?? Settings.Scaling.Horizontal, match.Vertical ?? Settings.Scaling.Vertical),
            match.Secrets ?? Settings.Secrets
        )
        {
            Identity = match.Identity ?? Settings.Identity,
            Routes = match.Routes ?? Settings.Routes,
            HealthChecks = HealthCheckTimings.Merge(Settings.HealthChecks, match.HealthChecks),
            Shutdown = match.Shutdown ?? Settings.Shutdown,
            Network = match.Network ?? Settings.Network,
        };
    }
}

/// <summary>The settings in <c>deployment/app.yaml</c> that an environment can set differently.</summary>
/// <param name="Scaling">How the app scales.</param>
/// <param name="Secrets">
/// Which of the service owner's shared secrets the app reads, or <c>null</c> for the runtime's default, which is none.
/// </param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record DeploymentSettings(Scaling Scaling, SecretAccess? Secrets)
{
    /// <summary>The identity the app has in the cloud, or <c>null</c> for none.</summary>
    public WorkloadIdentity? Identity { get; init; }

    /// <summary>More ways into the app than its own path, or <c>null</c> for none.</summary>
    public AppRoutes? Routes { get; init; }

    /// <summary>How the runtime checks the app's health, or <c>null</c> for the runtime's default.</summary>
    public HealthCheckTimings? HealthChecks { get; init; }

    /// <summary>How the app stops, or <c>null</c> for the runtime's default.</summary>
    public Shutdown? Shutdown { get; init; }

    /// <summary>How the app's connections behave, or <c>null</c> for the runtime's default.</summary>
    public Network? Network { get; init; }
}

/// <summary>
/// What an environment sets differently. Each setting it leaves out, as <c>null</c>, keeps the one of
/// <see cref="AppSpec.Settings"/>, and one it has replaces it as a whole. Health checks are replaced one check at a
/// time.
/// </summary>
/// <param name="Environment">The environment.</param>
/// <param name="Horizontal">How many replicas the app has there.</param>
/// <param name="Vertical">How much CPU and memory each replica has there.</param>
/// <param name="Secrets">Which of the service owner's shared secrets the app reads there.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record EnvironmentSettings(
    RuntimeEnvironment Environment,
    HorizontalScaling? Horizontal,
    VerticalScaling? Vertical,
    SecretAccess? Secrets
)
{
    /// <summary>The identity the app has in the cloud there.</summary>
    public WorkloadIdentity? Identity { get; init; }

    /// <summary>The more ways into the app there.</summary>
    public AppRoutes? Routes { get; init; }

    /// <summary>How the runtime checks the app's health there.</summary>
    public HealthCheckTimings? HealthChecks { get; init; }

    /// <summary>How the app stops there.</summary>
    public Shutdown? Shutdown { get; init; }

    /// <summary>How the app's connections behave there.</summary>
    public Network? Network { get; init; }
}

/// <summary>How the app scales. A direction left out gets the runtime's default.</summary>
/// <param name="Horizontal">How many replicas the app has.</param>
/// <param name="Vertical">How much CPU and memory each replica has.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Scaling(HorizontalScaling? Horizontal, VerticalScaling? Vertical);

/// <summary>How many replicas the app has.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record HorizontalScaling
{
    /// <summary>The most replicas an app can have.</summary>
    public const int MaxReplicas = 50;

    /// <summary>The highest CPU use, in percent of the CPU the app requests, that autoscaling can aim for.</summary>
    public const int MaxCpuUtilization = 1000;

    /// <summary>The highest memory use, in percent of the memory the app requests, that autoscaling can aim for.</summary>
    public const int MaxMemoryUtilization = 1000;

    private HorizontalScaling() { }

    /// <summary>The same number of replicas all the time.</summary>
    public sealed record Fixed : HorizontalScaling
    {
        internal Fixed(int replicas)
        {
            Replicas = replicas;
        }

        /// <summary>
        /// The number of replicas, from 0 to <see cref="MaxReplicas"/>. With 0 the app is deployed but does not run.
        /// </summary>
        public int Replicas { get; }
    }

    /// <summary>
    /// One instance. A deploy stops the running instance before it starts the new one, so the app is down for a
    /// moment. An instance the cluster replaces, such as when a pod is evicted or its machine drained, can run beside
    /// its replacement for a moment. Fixed with one replica runs two side by side for a moment during a deploy instead.
    /// </summary>
    public sealed record SingleInstance : HorizontalScaling
    {
        internal SingleInstance() { }
    }

    /// <summary>
    /// Between <see cref="Min"/> and <see cref="Max"/> replicas, by the app's CPU use, and by its memory use when
    /// <see cref="MemoryUtilization"/> is set.
    /// </summary>
    public sealed record Autoscaling : HorizontalScaling
    {
        internal Autoscaling(
            int min,
            int max,
            int? cpuUtilization,
            int? memoryUtilization = null,
            ScalingPace? scaleUp = null,
            ScalingPace? scaleDown = null
        )
        {
            Min = min;
            Max = max;
            CpuUtilization = cpuUtilization;
            MemoryUtilization = memoryUtilization;
            ScaleUp = scaleUp;
            ScaleDown = scaleDown;
        }

        /// <summary>The fewest replicas, from 1 to <see cref="Max"/>.</summary>
        public int Min { get; }

        /// <summary>The most replicas, up to <see cref="MaxReplicas"/>.</summary>
        public int Max { get; }

        /// <summary>
        /// The CPU use to aim for, in percent of the CPU the app requests, or <c>null</c> for the runtime's default.
        /// </summary>
        public int? CpuUtilization { get; }

        /// <summary>
        /// The memory use to aim for, in percent of the memory the app requests, or <c>null</c> to scale by CPU only.
        /// With both, autoscaling runs the replicas the more demanding of the two asks for.
        /// </summary>
        public int? MemoryUtilization { get; }

        /// <summary>How fast replicas are added, or <c>null</c> for the runtime's default.</summary>
        public ScalingPace? ScaleUp { get; }

        /// <summary>How fast replicas are removed, or <c>null</c> for the runtime's default.</summary>
        public ScalingPace? ScaleDown { get; }
    }
}

/// <summary>
/// How fast autoscaling changes the number of replicas in one direction. A field left out gets the runtime's default.
/// </summary>
/// <param name="WaitSeconds">
/// How long the app's use has to ask for the change before autoscaling makes it, so that a short peak or dip does not
/// add or remove replicas. From 0 to <see cref="MaxWaitSeconds"/>.
/// </param>
/// <param name="Rate">The most replicas autoscaling adds or removes in a period.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record ScalingPace(int? WaitSeconds, ScalingRate? Rate)
{
    /// <summary>The longest wait, an hour.</summary>
    public const int MaxWaitSeconds = 3600;
}

/// <summary>At most <paramref name="Replicas"/> replicas in <paramref name="PeriodSeconds"/> seconds.</summary>
/// <param name="Replicas">From 1 to <see cref="HorizontalScaling.MaxReplicas"/>.</param>
/// <param name="PeriodSeconds">From 1 to <see cref="MaxPeriodSeconds"/>.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record ScalingRate(int Replicas, int PeriodSeconds)
{
    /// <summary>The longest period, half an hour.</summary>
    public const int MaxPeriodSeconds = 1800;
}

/// <summary>How much CPU and memory each replica has.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record VerticalScaling
{
    private VerticalScaling() { }

    /// <summary>The same requests and limits all the time.</summary>
    public sealed record Fixed : VerticalScaling
    {
        internal Fixed(ComputeResources? requests, ComputeResources? limits)
        {
            Requests = requests;
            Limits = limits;
        }

        /// <summary>What the app requests, or <c>null</c> for the runtime's default.</summary>
        public ComputeResources? Requests { get; }

        /// <summary>The most the app may use, or <c>null</c> for the runtime's default.</summary>
        public ComputeResources? Limits { get; }
    }
}

/// <summary>An amount of CPU, of memory, or of both.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record ComputeResources
{
    private ComputeResources() { }

    /// <summary>The CPU, or <c>null</c> for the runtime's default.</summary>
    public abstract CpuQuantity? Cpu { get; }

    /// <summary>The memory, or <c>null</c> for the runtime's default.</summary>
    public abstract MemoryQuantity? Memory { get; }

    // The resources with these amounts, or null when there are none.
    internal static ComputeResources? Of(CpuQuantity? cpu, MemoryQuantity? memory) =>
        (cpu, memory) switch
        {
            ({ } c, { } m) => new CpuAndMemory(c, m),
            ({ } c, null) => new CpuOnly(c),
            (null, { } m) => new MemoryOnly(m),
            _ => null,
        };

    /// <summary>An amount of CPU, and the runtime's default memory.</summary>
    public sealed record CpuOnly : ComputeResources
    {
        internal CpuOnly(CpuQuantity cpu)
        {
            Cpu = cpu;
        }

        /// <inheritdoc />
        public override CpuQuantity Cpu { get; }

        /// <inheritdoc />
        public override MemoryQuantity? Memory => null;
    }

    /// <summary>An amount of memory, and the runtime's default CPU.</summary>
    public sealed record MemoryOnly : ComputeResources
    {
        internal MemoryOnly(MemoryQuantity memory)
        {
            Memory = memory;
        }

        /// <inheritdoc />
        public override CpuQuantity? Cpu => null;

        /// <inheritdoc />
        public override MemoryQuantity Memory { get; }
    }

    /// <summary>An amount of CPU and of memory.</summary>
    public sealed record CpuAndMemory : ComputeResources
    {
        internal CpuAndMemory(CpuQuantity cpu, MemoryQuantity memory)
        {
            Cpu = cpu;
            Memory = memory;
        }

        /// <inheritdoc />
        public override CpuQuantity Cpu { get; }

        /// <inheritdoc />
        public override MemoryQuantity Memory { get; }
    }
}

/// <summary>An amount of CPU, in whole cores such as <c>1</c> or <c>0.5</c>, or in millicores such as <c>250m</c>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record CpuQuantity
{
    private const int MaxDecimals = 3;
    private const int MaxDigits = 6;

    private CpuQuantity(string value, long millicores)
    {
        Value = value;
        Millicores = millicores;
    }

    /// <summary>The quantity as written, such as <c>250m</c> or <c>1</c>.</summary>
    public string Value { get; }

    /// <summary>The quantity in thousandths of a core.</summary>
    public long Millicores { get; }

    /// <summary>
    /// Parses a positive amount: millicores as digits and <c>m</c>, or cores as digits with up to three decimals.
    /// </summary>
    public static bool TryParse(string? value, out CpuQuantity? quantity)
    {
        quantity = null;
        if (value is null || value.Length == 0)
        {
            return false;
        }

        long millicores;
        if (value[value.Length - 1] == 'm')
        {
            string digits = value.Substring(0, value.Length - 1);
            if (!IsDigits(digits) || digits[0] == '0')
            {
                return false;
            }

            millicores = long.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            int dot = value.AsSpan().IndexOf('.');
            string whole = dot < 0 ? value : value.Substring(0, dot);
            string fraction = dot < 0 ? string.Empty : value.Substring(dot + 1);
            if (!IsDigits(whole) || (dot >= 0 && (fraction.Length is 0 or > MaxDecimals || !IsDigits(fraction))))
            {
                return false;
            }

            millicores =
                (long.Parse(whole, System.Globalization.CultureInfo.InvariantCulture) * 1000)
                + (
                    fraction.Length == 0
                        ? 0
                        : long.Parse(
                            fraction.PadRight(MaxDecimals, '0'),
                            System.Globalization.CultureInfo.InvariantCulture
                        )
                );
        }

        if (millicores <= 0)
        {
            return false;
        }

        quantity = new CpuQuantity(value, millicores);
        return true;
    }

    private static bool IsDigits(string value) => value.Length is > 0 and <= MaxDigits && value.All(AsciiText.IsDigit);

    /// <summary>Returns <see cref="Value"/>.</summary>
    public override string ToString() => Value;
}

/// <summary>An amount of memory, in mebibytes such as <c>512Mi</c> or gibibytes such as <c>1Gi</c>.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record MemoryQuantity
{
    private const int MaxDigits = 6;
    private const int MebibytesPerGibibyte = 1024;

    private MemoryQuantity(string value, long mebibytes)
    {
        Value = value;
        Mebibytes = mebibytes;
    }

    /// <summary>The quantity as written, such as <c>512Mi</c>.</summary>
    public string Value { get; }

    /// <summary>The quantity in mebibytes.</summary>
    public long Mebibytes { get; }

    /// <summary>Parses a positive whole number of <c>Mi</c> or <c>Gi</c>, without leading zeros.</summary>
    public static bool TryParse(string? value, out MemoryQuantity? quantity)
    {
        quantity = null;
        if (value is null || value.Length < 3)
        {
            return false;
        }

        string unit = value.Substring(value.Length - 2);
        string digits = value.Substring(0, value.Length - 2);
        if (
            unit is not ("Mi" or "Gi")
            || digits.Length > MaxDigits
            || digits[0] == '0'
            || !digits.All(AsciiText.IsDigit)
        )
        {
            return false;
        }

        long number = long.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        quantity = new MemoryQuantity(value, unit == "Gi" ? number * MebibytesPerGibibyte : number);
        return true;
    }

    /// <summary>Returns <see cref="Value"/>.</summary>
    public override string ToString() => Value;
}

/// <summary>
/// Which of the service owner's shared secrets the app reads. It always reads its own, whose names start with its
/// prefix.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record SecretAccess
{
    private SecretAccess() { }

    /// <summary>No shared secret, as an empty list of names says.</summary>
    public sealed record None : SecretAccess
    {
        internal None() { }
    }

    /// <summary>The shared secrets with these names.</summary>
    public sealed record Named : SecretAccess
    {
        internal Named(string first, IEnumerable<string> rest)
        {
            Names = [first, .. rest];
        }

        /// <summary>The names, each once, in the order the file lists them. There is at least one.</summary>
        public ValueList<string> Names { get; }
    }

    /// <summary>Every secret in the service owner's vault.</summary>
    public static SecretAccess Everything { get; } = new All();

    /// <summary>The secrets with these names, each once in the order given, or none when there are none.</summary>
    /// <exception cref="ArgumentException">A name is not a secret's.</exception>
    public static SecretAccess Of(IEnumerable<string> names)
    {
        SerializationCompat.ThrowIfNull(names, nameof(names));
        string[] distinct = [.. names.Distinct(StringComparer.Ordinal)];
        if (distinct.FirstOrDefault(name => !IsName(name)) is { } invalid)
        {
            throw new ArgumentException($"{invalid} is not the name of a secret.", nameof(names));
        }

        return distinct.Length == 0 ? new None() : new Named(distinct[0], distinct.Skip(1));
    }

    /// <summary>Whether a name is a secret's: 1 to 127 letters, digits and hyphens, as Azure Key Vault allows.</summary>
    public static bool IsName(string name) => name is not null && IsSecretName(name);

    /// <summary>Every secret in the service owner's vault, as v8 apps can read today.</summary>
    public sealed record All : SecretAccess
    {
        internal All() { }
    }

    // 1 to 127 letters, digits and hyphens, as Azure Key Vault allows.
    internal static bool IsSecretName(string name) =>
        name.Length is > 0 and <= 127 && name.All(c => AsciiText.IsLetterOrDigit(c) || c == '-');
}

/// <summary>The identity the app has in the cloud, which it uses to call the service owner's cloud resources.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record WorkloadIdentity
{
    private WorkloadIdentity() { }

    /// <summary>
    /// A managed identity or app registration in the service owner's Microsoft Entra ID. The service owner gives it a
    /// federated credential for the app's own service account, which is <c>&lt;org&gt;-&lt;app&gt;-deployment</c>.
    /// </summary>
    public sealed record Azure : WorkloadIdentity
    {
        internal Azure(string clientId)
        {
            ClientId = clientId;
        }

        /// <summary>The identity's client id, a GUID in lower case.</summary>
        public string ClientId { get; }

        // A GUID as 8-4-4-4-12 hexadecimal digits, which is how Entra ID writes a client id.
        internal static bool IsClientId(string value) =>
            value.Length == 36
            && value
                .Select((c, i) => i is 8 or 13 or 18 or 23 ? c == '-' : AsciiText.IsDigit(c) || c is >= 'a' and <= 'f')
                .All(ok => ok);
    }
}

/// <summary>
/// More ways into the app, besides its own path <c>/&lt;org&gt;/&lt;app&gt;/</c> on its service owner's host. The app
/// answers on each of its hosts under each of its paths.
/// </summary>
/// <param name="HostNames">
/// Other names of the service owner, each the first part of a host in the environment's domain, as the service owner's
/// own code is in <c>&lt;org&gt;.apps.altinn.no</c>. Empty for none.
/// </param>
/// <param name="Paths">Other paths, such as <c>/api/</c>, each with everything under it. Empty for none.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppRoutes(ValueList<string> HostNames, ValueList<string> Paths)
{
    /// <summary>The longest path.</summary>
    public const int MaxPathLength = 200;

    // A DNS label in lower case: 1 to 63 letters, digits and hyphens, not first or last.
    internal static bool IsHostName(string value) =>
        value.Length is > 0 and <= 63
        && value[0] != '-'
        && value[value.Length - 1] != '-'
        && value.All(c => AsciiText.IsDigit(c) || c is >= 'a' and <= 'z' || c == '-');

    // A path from the root that ends with a slash, of names of letters, digits and the URL's unreserved . _ ~ -. Neither
    // . nor .. is a name.
    internal static bool IsPath(string value)
    {
        if (value.Length is < 3 or > MaxPathLength || value[0] != '/' || value[value.Length - 1] != '/')
        {
            return false;
        }

        foreach (string name in value.Substring(1, value.Length - 2).Split('/'))
        {
            if (
                name.Length == 0
                || name is "." or ".."
                || !name.All(c => AsciiText.IsLetterOrDigit(c) || c is '.' or '_' or '~' or '-')
            )
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// How the runtime checks the app's health. A check left out gets the runtime's default.
/// </summary>
/// <param name="Startup">The check until the app has started, which holds off the others.</param>
/// <param name="Readiness">The check that takes the app out of the way of requests while it fails.</param>
/// <param name="Liveness">The check that restarts the app when it fails.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record HealthCheckTimings(HealthCheckTiming? Startup, HealthCheckTiming? Readiness, HealthCheckTiming? Liveness)
{
    // The checks of the spec, with each check an environment has in its place.
    internal static HealthCheckTimings? Merge(HealthCheckTimings? spec, HealthCheckTimings? environment) =>
        (spec, environment) switch
        {
            (_, null) => spec,
            (null, _) => environment,
            _ => new HealthCheckTimings(
                environment.Startup ?? spec.Startup,
                environment.Readiness ?? spec.Readiness,
                environment.Liveness ?? spec.Liveness
            ),
        };
}

/// <summary>
/// How often the runtime checks, how long it waits for an answer, and how many checks in a row fail before it acts. A
/// field left out gets the runtime's default.
/// </summary>
/// <param name="IntervalSeconds">From 1 to <see cref="MaxSeconds"/>.</param>
/// <param name="TimeoutSeconds">From 1 to <see cref="MaxSeconds"/>.</param>
/// <param name="Failures">From 1 to <see cref="MaxFailures"/>.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record HealthCheckTiming(int? IntervalSeconds, int? TimeoutSeconds, int? Failures)
{
    /// <summary>The longest interval and timeout, five minutes.</summary>
    public const int MaxSeconds = 300;

    /// <summary>The most failures in a row.</summary>
    public const int MaxFailures = 1000;
}

/// <summary>How the app stops.</summary>
/// <param name="GracePeriodSeconds">
/// How long the app has from when it is asked to stop until it is killed. The runtime keeps the last
/// <see cref="ReservedSeconds"/> of it for the network proxy, so it is from <see cref="MinGracePeriodSeconds"/> to
/// <see cref="MaxGracePeriodSeconds"/>.
/// </param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Shutdown(int GracePeriodSeconds)
{
    /// <summary>What the runtime keeps of the grace period for the network proxy.</summary>
    public const int ReservedSeconds = 10;

    /// <summary>The shortest grace period: a second more than the runtime keeps.</summary>
    public const int MinGracePeriodSeconds = ReservedSeconds + 1;

    /// <summary>The longest grace period, an hour.</summary>
    public const int MaxGracePeriodSeconds = 3600;
}

/// <summary>How the app's connections behave.</summary>
/// <param name="ConnectTimeoutSeconds">
/// How long a connection the app opens to another service may take to open, from 1 to
/// <see cref="MaxConnectTimeoutSeconds"/>.
/// </param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Network(int ConnectTimeoutSeconds)
{
    /// <summary>The longest timeout, five minutes.</summary>
    public const int MaxConnectTimeoutSeconds = 300;
}
