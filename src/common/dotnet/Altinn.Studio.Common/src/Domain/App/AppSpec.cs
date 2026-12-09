using System;
using System.Collections.Generic;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// What an app needs from the runtime, as it says in <c>deployment/app.yaml</c>: its scaling, which shared secrets it
/// reads, and for an app that is not a forms app its runtime version.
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
    public const string FilePath = "deployment/app.yaml";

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
        );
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
sealed record DeploymentSettings(Scaling Scaling, SecretAccess? Secrets);

/// <summary>
/// What an environment sets differently. Each setting it leaves out, as <c>null</c>, keeps the one of
/// <see cref="AppSpec.Settings"/>, and one it has replaces it as a whole.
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
);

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

    /// <summary>Between <see cref="Min"/> and <see cref="Max"/> replicas, by the app's CPU use.</summary>
    public sealed record Autoscaling : HorizontalScaling
    {
        internal Autoscaling(int min, int max, int? cpuUtilization)
        {
            Min = min;
            Max = max;
            CpuUtilization = cpuUtilization;
        }

        /// <summary>The fewest replicas, from 1 to <see cref="Max"/>.</summary>
        public int Min { get; }

        /// <summary>The most replicas, up to <see cref="MaxReplicas"/>.</summary>
        public int Max { get; }

        /// <summary>
        /// The CPU use to aim for, in percent of the CPU the app requests, or <c>null</c> for the runtime's default.
        /// </summary>
        public int? CpuUtilization { get; }
    }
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

    /// <summary>Every secret in the service owner's vault, as v8 apps can read today.</summary>
    public sealed record All : SecretAccess
    {
        internal All() { }
    }

    // 1 to 127 letters, digits and hyphens, as Azure Key Vault allows.
    internal static bool IsSecretName(string name) =>
        name.Length is > 0 and <= 127 && name.All(c => AsciiText.IsLetterOrDigit(c) || c == '-');
}
