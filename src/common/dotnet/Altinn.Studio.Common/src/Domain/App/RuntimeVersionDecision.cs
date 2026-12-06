using System;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The runtime version of a release of an app, which Studio decides once and records on the app's image.
/// </summary>
/// <remarks>
/// A forms app gets the runtime version the version of its library implies, since the library is what talks to the
/// runtime, and cannot set another. An app that is not a forms app sets it in <c>deployment/app.yaml</c>. The runtime never
/// infers the version again, so anything unclear stops the release.
/// </remarks>
public abstract record RuntimeVersionDecision
{
    private RuntimeVersionDecision() { }

    /// <summary>Decides the runtime version of a release.</summary>
    /// <param name="app">What the app's files say about it.</param>
    /// <param name="spec">The app's <c>deployment/app.yaml</c>, or <c>null</c> when it has none.</param>
    /// <param name="contract">The contract, with the runtime versions this build knows.</param>
    public static RuntimeVersionDecision Decide(AppDescription app, AppSpec? spec, AppContract contract)
    {
        if (Package(app) is not { } package)
        {
            return DecideOther(app, spec, contract);
        }

        RuntimeVersionDecision decision = DecideFormsApp(package, spec, contract);

        // A v9 backend with the frontend of v8 is on no runtime version, and would not work on any.
        return decision is Decided && app is AppDescription.FormsApp.Inconsistent inconsistent
            ? new Stopped(
                RuntimeVersionStopReason.InconsistentApp,
                $"The app references {package.Name} {package.Version}, but {AppFrontendVersionReader.IndexPath} "
                    + $"loads app frontend {inconsistent.FrontendVersion?.Value}, which goes with v8. Run studioctl "
                    + "app upgrade, which moves the page's customizations to v9, or remove the page."
            )
            : decision;
    }

    private static RuntimeVersionDecision DecideFormsApp(FormsAppLibrary package, AppSpec? spec, AppContract contract)
    {
        if (spec?.RuntimeVersion is { } declared)
        {
            return new Stopped(
                RuntimeVersionStopReason.RuntimeVersionInFormsApp,
                $"deployment/app.yaml sets spec.runtimeVersion to {declared}, but {package.Name} decides the runtime "
                    + "version of the app. Remove spec.runtimeVersion."
            );
        }

        // The contract's ranges are in order, so the first range starts at the first version that implements one.
        SemanticVersion? first =
            contract.FormsAppRuntimeVersions.Count > 0 ? contract.FormsAppRuntimeVersions[0].From : null;
        bool beforeContract = package.SemanticVersion is { } exact
            ? first is null || exact < first
            : IsFloatingBelow(package.Version, first);
        if (beforeContract)
        {
            return spec is null
                ? new Legacy()
                : new Stopped(
                    RuntimeVersionStopReason.DeploymentFileInLegacyApp,
                    $"The app has deployment/app.yaml, but {package.Name} {package.Version} implements no runtime "
                        + $"version. Upgrade to {package.Name} {first?.Value} or later, or remove deployment/app.yaml."
                );
        }

        if (package.SemanticVersion is not { } version)
        {
            return new Stopped(
                RuntimeVersionStopReason.FormsAppLibraryVersionNotExact,
                $"The app references {package.Name} {package.Version}, which is not one exact version, so Studio "
                    + "cannot tell which runtime version the app is on. Reference an exact version."
            );
        }

        if (contract.FormsAppRuntimeVersions.FirstOrDefault(r => r.IsImplementedBy(version)) is { } range)
        {
            return new Decided(range.Version, DecidedBy.FormsAppLibraryVersion);
        }

        return new Stopped(
            RuntimeVersionStopReason.UnknownRuntimeVersion,
            $"{package.Name} {package.Version} implies no runtime version that this version of Studio knows. Update "
                + "the tool, or use a released version of the libraries."
        );
    }

    // Whether every version a floating reference such as 8.* or 9.0.0-preview.* can resolve to comes before the first
    // version that implements a runtime version. It says no when it cannot tell, such as for 9.* or 9.0.0-preview.1*.
    private static bool IsFloatingBelow(string floating, SemanticVersion? first)
    {
        if (first is null)
        {
            return true;
        }

        int star = floating.AsSpan().IndexOf('*');
        if (star <= 0 || floating[star - 1] is not ('.' or '-' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')))
        {
            return false;
        }

        // Every version it resolves to starts with the text before the star. Unless the first version does too, the
        // lowest of them shows on which side of the first version all of them are.
        string prefix = floating.Substring(0, star);
        if (first.Value.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        string lowest = prefix.TrimEnd('.', '-');
        int dash = lowest.AsSpan().IndexOf('-');
        string core = dash < 0 ? lowest : lowest.Substring(0, dash);
        string preRelease = dash < 0 ? string.Empty : lowest.Substring(dash);
        while (core.Count(c => c == '.') < 2)
        {
            core += ".0";
        }

        return SemanticVersion.TryParse(core + preRelease, out SemanticVersion? low) && low < first;
    }

    // An app without Altinn.App.
    private static RuntimeVersionDecision DecideOther(AppDescription app, AppSpec? spec, AppContract contract)
    {
        if (spec is null)
        {
            return new Legacy();
        }

        if (app is AppDescription.FormsApp)
        {
            return new Stopped(
                RuntimeVersionStopReason.FormsAppLibraryVersionNotExact,
                "The app has deployment/app.yaml, but Studio cannot read which version of Altinn.App the app's "
                    + "project references. Reference Altinn.App.Api with an exact version in App/App.csproj."
            );
        }

        if (spec.RuntimeVersion is not { } declared)
        {
            return new Stopped(
                RuntimeVersionStopReason.RuntimeVersionMissing,
                "deployment/app.yaml has no spec.runtimeVersion, which an app without Altinn.App has to set."
            );
        }

        return contract.Find(declared) is null
            ? new Stopped(
                RuntimeVersionStopReason.UnknownRuntimeVersion,
                $"deployment/app.yaml sets spec.runtimeVersion to {declared}, which this version of Studio does not "
                    + "know. Update the tool, or set a runtime version it knows."
            )
            : new Decided(declared, DecidedBy.DeploymentFile);
    }

    // A v8 app that gets the libraries through a package of its own has none, and neither has a forms app whose
    // project could not be read.
    private static FormsAppLibrary? Package(AppDescription app) =>
        app switch
        {
            AppDescription.FormsApp.V8OrEarlier v8 => v8.Library,
            AppDescription.FormsApp.V9OrLater v9 => v9.Library,
            AppDescription.FormsApp.Inconsistent inconsistent => inconsistent.Library,
            _ => null,
        };

    /// <summary>The release has a runtime version, and gets its setup.</summary>
    /// <param name="Version">The runtime version.</param>
    /// <param name="By">What decided it.</param>
    public sealed record Decided(RuntimeVersion Version, DecidedBy By) : RuntimeVersionDecision;

    /// <summary>The release is legacy: it has no runtime version, and gets the setup v8 apps have.</summary>
    public sealed record Legacy : RuntimeVersionDecision;

    /// <summary>The release stops, since the runtime version is not clear.</summary>
    /// <param name="Reason">Why.</param>
    /// <param name="Message">What is wrong, and what the app developer can do.</param>
    public sealed record Stopped(RuntimeVersionStopReason Reason, string Message) : RuntimeVersionDecision;
}

/// <summary>What decided a runtime version.</summary>
public enum DecidedBy
{
    /// <summary><c>spec.runtimeVersion</c> in <c>deployment/app.yaml</c>, for an app without Altinn.App.</summary>
    DeploymentFile,

    /// <summary>The version of the forms app library that the app's project references.</summary>
    FormsAppLibraryVersion,
}

/// <summary>Why the runtime version is not clear.</summary>
public enum RuntimeVersionStopReason
{
    /// <summary>A forms app sets <c>spec.runtimeVersion</c>, which the version of its library decides.</summary>
    RuntimeVersionInFormsApp,

    /// <summary>The reference to the library is not one exact version, or cannot be read.</summary>
    FormsAppLibraryVersionNotExact,

    /// <summary>A forms app on a library from before the first runtime version has <c>deployment/app.yaml</c>.</summary>
    DeploymentFileInLegacyApp,

    /// <summary>An app that is not a forms app does not set <c>spec.runtimeVersion</c>.</summary>
    RuntimeVersionMissing,

    /// <summary>
    /// The version of the app's library implies a runtime version, but its index page loads an app frontend that goes with
    /// v8.
    /// </summary>
    InconsistentApp,

    /// <summary>
    /// The app is on a runtime version this build does not know, so an older tool can tell its user to update.
    /// </summary>
    UnknownRuntimeVersion,
}
