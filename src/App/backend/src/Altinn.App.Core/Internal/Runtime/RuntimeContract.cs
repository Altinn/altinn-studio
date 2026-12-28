namespace Altinn.App.Core.Internal.Runtime;

/// <summary>
/// What runtime version 9's contract says about runtime configuration. <c>RuntimeContractGenerator</c> writes the rest of
/// this class, and <see cref="RuntimeFeature"/>, from the contract files in src/common/app-contract.
/// </summary>
internal static partial class RuntimeContract;

/// <summary>A key of runtime configuration, which the runtime supplies and the app does not.</summary>
/// <param name="Name">The configuration key, such as <c>PlatformSettings:ApiStorageEndpoint</c>.</param>
/// <param name="Required">When the startup check requires it.</param>
/// <param name="AppliesWhileRunning">Whether a change reaches the app without a restart.</param>
/// <param name="LocalRun">Whether studioctl supplies it in a local run.</param>
/// <param name="UnavailableIn">The environments that do not supply it.</param>
internal sealed record RuntimeKey(
    string Name,
    RuntimeKeyRequirement Required,
    bool AppliesWhileRunning,
    bool LocalRun,
    string[] UnavailableIn
);

/// <summary>When the startup check requires a key.</summary>
internal abstract record RuntimeKeyRequirement
{
    private RuntimeKeyRequirement() { }

    /// <summary>Always.</summary>
    internal sealed record AlwaysRequired : RuntimeKeyRequirement;

    /// <summary>Never: when the key is missing, what it is for is off.</summary>
    internal sealed record NotRequired : RuntimeKeyRequirement;

    /// <summary>When the app has turned <paramref name="Feature"/> on.</summary>
    /// <param name="Feature">The feature.</param>
    internal sealed record RequiredForFeature(RuntimeFeature Feature) : RuntimeKeyRequirement;

    internal static RuntimeKeyRequirement Always() => new AlwaysRequired();

    internal static RuntimeKeyRequirement Optional() => new NotRequired();

    internal static RuntimeKeyRequirement ForFeature(RuntimeFeature feature) => new RequiredForFeature(feature);
}

/// <summary>Where the runtime supplies a feature's configuration.</summary>
/// <param name="Feature">The feature.</param>
/// <param name="Name">Its name in the contract.</param>
/// <param name="OnlyIn">The only environments that supply it, or empty when every environment and a local run do.</param>
internal sealed record RuntimeFeatureSupply(RuntimeFeature Feature, string Name, string[] OnlyIn);
