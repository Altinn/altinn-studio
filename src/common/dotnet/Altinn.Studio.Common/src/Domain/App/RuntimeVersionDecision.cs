using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The runtime version of a release of an app, which the build decides once and records on the app's image.
/// </summary>
/// <remarks>
/// An app gets the runtime version it sets in <c>spec.runtimeVersion</c> of <c>deployment/app.yaml</c>, and
/// otherwise the one its Altinn.App libraries implement. An app with no runtime version gets the setup v8 apps have:
/// apps on v8 or earlier libraries, on previews of v9 from before the contract, and apps of other kinds that have no
/// <c>deployment/app.yaml</c>. Everything else that leaves the version unclear stops the build, since the runtime
/// never infers it again.
/// </remarks>
public abstract record RuntimeVersionDecision
{
    private RuntimeVersionDecision() { }

    /// <summary>Decides the runtime version of a release.</summary>
    /// <param name="app">What the app's files say about it.</param>
    /// <param name="hasDeploymentFile">Whether the app has <c>deployment/app.yaml</c>.</param>
    /// <param name="declared">The runtime version the file sets, if it sets one.</param>
    /// <param name="supported">The runtime versions in the contract file.</param>
    public static RuntimeVersionDecision Decide(
        AppDescription app,
        bool hasDeploymentFile,
        RuntimeVersion? declared,
        IReadOnlyList<RuntimeVersionSupport> supported
    )
    {
        if (declared is { } version && !hasDeploymentFile)
        {
            throw new ArgumentException("Only deployment/app.yaml can set a runtime version.", nameof(declared));
        }

        AltinnAppPackage? package = Package(app);
        List<RuntimeVersion>? implemented = package?.SemanticVersion is { } altinnApp
            ? [.. supported.Where(s => s.IsImplementedBy(altinnApp)).Select(s => s.Version).Distinct().OrderBy(v => v)]
            : null;

        return declared is { } set
            ? DecideDeclared(app, set, package, implemented, supported)
            : DecideFromLibraries(hasDeploymentFile, package, implemented, supported);
    }

    private static RuntimeVersionDecision DecideDeclared(
        AppDescription app,
        RuntimeVersion declared,
        AltinnAppPackage? package,
        List<RuntimeVersion>? implemented,
        IReadOnlyList<RuntimeVersionSupport> supported
    )
    {
        if (!supported.Any(s => s.Version == declared))
        {
            return new Stopped(
                $"deployment/app.yaml sets spec.runtimeVersion to {declared}, which is not a runtime version. "
                    + $"The runtime versions are {List(supported.Select(s => s.Version).Distinct().OrderBy(v => v))}."
            );
        }

        // An app of another kind has no libraries of ours to contradict it.
        if (app is not AppDescription.FormApp)
        {
            return new Decided(declared, DecidedBy.DeploymentFile);
        }

        if (package is null || implemented is null)
        {
            return new Stopped(
                $"deployment/app.yaml sets spec.runtimeVersion to {declared}, but the build cannot read which "
                    + "version of Altinn.App the app's project references, so it cannot check that the app's "
                    + "libraries implement it. Reference Altinn.App.Api with an exact version in App/App.csproj."
            );
        }

        return implemented.Contains(declared)
            ? new Decided(declared, DecidedBy.DeploymentFile)
            : new Stopped(
                $"deployment/app.yaml sets spec.runtimeVersion to {declared}, but {package.Name} {package.Version} "
                    + (
                        implemented.Count == 0
                            ? "implements no runtime version."
                            : $"implements runtime version {List(implemented)}."
                    )
                    + " Upgrade the app's libraries, or set a runtime version they implement."
            );
    }

    private static RuntimeVersionDecision DecideFromLibraries(
        bool hasDeploymentFile,
        AltinnAppPackage? package,
        List<RuntimeVersion>? implemented,
        IReadOnlyList<RuntimeVersionSupport> supported
    )
    {
        if (implemented is { Count: 1 })
        {
            return new Decided(implemented[0], DecidedBy.AltinnAppVersion);
        }

        if (implemented is { Count: > 1 })
        {
            return new Stopped(
                $"{package!.Name} {package.Version} implements runtime versions {List(implemented)}. "
                    + "Set the one the app is on in spec.runtimeVersion in deployment/app.yaml."
            );
        }

        // Libraries from before the first runtime version: v8 and earlier, and the previews of v9 before it.
        bool beforeContract = package is { SemanticVersion: { } exact }
            ? supported.All(s => exact < s.From)
            : package is { Major: < RuntimeVersion.First };
        if (beforeContract && !hasDeploymentFile)
        {
            return new None();
        }

        if (package is { SemanticVersion: not null } && !beforeContract)
        {
            return new Stopped(
                $"{package.Name} {package.Version} implements no runtime version this build knows of. "
                    + "Use a released version of the libraries, or set spec.runtimeVersion in deployment/app.yaml."
            );
        }

        if (package is { SemanticVersion: null } && !beforeContract)
        {
            return new Stopped(
                $"The app references {package.Name} {package.Version}, which is not one exact version, so the build "
                    + "cannot tell which runtime version the app is on. Reference an exact version."
            );
        }

        return hasDeploymentFile
            ? new Stopped(
                "The app has deployment/app.yaml, but its libraries implement no runtime version, and the file does "
                    + "not set spec.runtimeVersion. Set it, or remove deployment/app.yaml from an app on v8."
            )
            : new None();
    }

    // The Altinn.App package that the app's files prove. A v8 app that gets the libraries through a package of its own
    // has none, and is on v8 by its app frontend.
    private static AltinnAppPackage? Package(AppDescription app) =>
        app switch
        {
            AppDescription.FormApp.V8OrEarlier v8 => v8.AltinnApp,
            AppDescription.FormApp.V9OrLater v9 => v9.AltinnApp,
            AppDescription.FormApp.Inconsistent inconsistent => inconsistent.AltinnApp,
            _ => null,
        };

    private static string List(IEnumerable<RuntimeVersion> versions) =>
        string.Join(" and ", versions.Select(v => v.Number.ToString(CultureInfo.InvariantCulture)));

    /// <summary>The release has a runtime version, and gets its setup.</summary>
    /// <param name="Version">The runtime version.</param>
    /// <param name="By">What decided it.</param>
    public sealed record Decided(RuntimeVersion Version, DecidedBy By) : RuntimeVersionDecision;

    /// <summary>The release has no runtime version, and gets the setup v8 apps have.</summary>
    public sealed record None : RuntimeVersionDecision;

    /// <summary>The build stops, since the runtime version is not clear.</summary>
    /// <param name="Reason">What is wrong, and what the app developer can do, in a sentence or two.</param>
    public sealed record Stopped(string Reason) : RuntimeVersionDecision;
}

/// <summary>What decided a runtime version.</summary>
public enum DecidedBy
{
    /// <summary><c>spec.runtimeVersion</c> in <c>deployment/app.yaml</c>.</summary>
    DeploymentFile,

    /// <summary>The version of the Altinn.App package that the app's project references.</summary>
    AltinnAppVersion,
}
