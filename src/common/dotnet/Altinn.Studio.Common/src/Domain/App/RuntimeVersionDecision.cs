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
internal abstract record RuntimeVersionDecision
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
        return decision is Decided && app is AppDescription.FormsApp.Inconsistent { FrontendVersion: { } frontend }
            ? new Stopped(new RuntimeVersionRefusal.LibraryAndFrontendDisagree(package, frontend))
            : decision;
    }

    private static RuntimeVersionDecision DecideFormsApp(FormsAppLibrary package, AppSpec? spec, AppContract contract)
    {
        if (spec?.RuntimeVersion is { } declared)
        {
            return new Stopped(new RuntimeVersionRefusal.SetByFormsApp(package, declared));
        }

        // The contract's ranges are in order, and there is at least one, so the first range starts at the first version
        // that implements a runtime version.
        SemanticVersion first = contract.FormsAppRuntimeVersions[0].From;
        bool beforeContract = package.SemanticVersion is { } exact
            ? exact < first
            : IsFloatingBelow(package.Version, first);
        if (beforeContract)
        {
            return spec is null
                ? new WithoutRuntimeVersion()
                : new Stopped(new RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions(package, first));
        }

        if (package.SemanticVersion is not { } version)
        {
            return new Stopped(new RuntimeVersionRefusal.LibraryVersionNotExact(package));
        }

        if (contract.FormsAppRuntimeVersions.FirstOrDefault(r => r.IsImplementedBy(version)) is { } range)
        {
            return new Decided(range.Version);
        }

        return new Stopped(new RuntimeVersionRefusal.UnknownForLibrary(package));
    }

    // Whether every version a floating reference such as 8.* or 9.0.0-preview.* can resolve to comes before the first
    // version that implements a runtime version. It says no when it cannot tell, such as for 9.* or 9.0.0-preview.1*.
    private static bool IsFloatingBelow(string floating, SemanticVersion first)
    {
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
            return new WithoutRuntimeVersion();
        }

        if (app is AppDescription.FormsApp formsApp)
        {
            return new Stopped(new RuntimeVersionRefusal.LibraryVersionUnknown(formsApp.LibraryReference));
        }

        if (spec.RuntimeVersion is not { } declared)
        {
            return new Stopped(new RuntimeVersionRefusal.MissingInSpecFile());
        }

        return contract.Find(declared) is null
            ? new Stopped(new RuntimeVersionRefusal.UnknownInSpecFile(declared))
            : new Decided(declared);
    }

    // A v8 app that gets the libraries through a package of its own has none, and neither has a forms app whose
    // project could not be read.
    private static FormsAppLibrary? Package(AppDescription app) =>
        app switch
        {
            AppDescription.FormsApp.LibraryV8OrEarlier v8 => v8.Library,
            AppDescription.FormsApp.LibraryV9OrLater v9 => v9.Library,
            AppDescription.FormsApp.Inconsistent inconsistent => inconsistent.Library,
            _ => null,
        };

    /// <summary>The release has a runtime version, and gets its setup.</summary>
    /// <param name="Version">The runtime version.</param>
    public sealed record Decided(RuntimeVersion Version) : RuntimeVersionDecision;

    /// <summary>The release has no runtime version, and gets the setup v8 apps have.</summary>
    public sealed record WithoutRuntimeVersion : RuntimeVersionDecision;

    /// <summary>The release stops, since the runtime version is not clear.</summary>
    /// <param name="Refusal">Why.</param>
    public sealed record Stopped(RuntimeVersionRefusal Refusal) : RuntimeVersionDecision;
}

/// <summary>
/// Why the runtime version of a release is not clear, with what explains it. A host words it for its users.
/// </summary>
public abstract record RuntimeVersionRefusal
{
    private RuntimeVersionRefusal() { }

    /// <summary>
    /// A forms app sets <c>spec.runtimeVersion</c> in <c>deployment/app.yaml</c>, which the version of its library
    /// decides.
    /// </summary>
    /// <param name="Library">The library the app references.</param>
    /// <param name="Declared">The runtime version the file sets.</param>
    public sealed record SetByFormsApp(FormsAppLibrary Library, RuntimeVersion Declared) : RuntimeVersionRefusal;

    /// <summary>
    /// A forms app has <c>deployment/app.yaml</c>, but its library is from before the first version that implements a
    /// runtime version.
    /// </summary>
    /// <param name="Library">The library the app references.</param>
    /// <param name="FirstLibraryVersion">The first version of the library that implements a runtime version.</param>
    public sealed record SpecFileBeforeRuntimeVersions(FormsAppLibrary Library, SemanticVersion FirstLibraryVersion)
        : RuntimeVersionRefusal;

    /// <summary>
    /// The library implies a runtime version, but the index page loads an app frontend that goes with v8, so the app
    /// would work on none.
    /// </summary>
    /// <param name="Library">The library the app references.</param>
    /// <param name="Frontend">The app frontend the index page loads.</param>
    public sealed record LibraryAndFrontendDisagree(FormsAppLibrary Library, AppFrontendVersion Frontend)
        : RuntimeVersionRefusal;

    /// <summary>The app references a version of the library that is not one exact version, such as <c>9.*</c>.</summary>
    /// <param name="Library">The library the app references, with the version as written.</param>
    public sealed record LibraryVersionNotExact(FormsAppLibrary Library) : RuntimeVersionRefusal;

    /// <summary>A forms app has <c>deployment/app.yaml</c>, but the version of its library cannot be read.</summary>
    /// <param name="Reference">
    /// The reference to the library, whose version is not known, or <c>null</c> when the project the app is built from
    /// references none.
    /// </param>
    public sealed record LibraryVersionUnknown(PackageReference? Reference) : RuntimeVersionRefusal;

    /// <summary>The version of the library implies no runtime version that this build knows.</summary>
    /// <param name="Library">The library the app references.</param>
    public sealed record UnknownForLibrary(FormsAppLibrary Library) : RuntimeVersionRefusal;

    /// <summary><c>deployment/app.yaml</c> sets a runtime version that this build does not know.</summary>
    /// <param name="Declared">The runtime version the file sets.</param>
    public sealed record UnknownInSpecFile(RuntimeVersion Declared) : RuntimeVersionRefusal;

    /// <summary>
    /// <c>deployment/app.yaml</c> of an app that is not a forms app sets no <c>spec.runtimeVersion</c>, which such an
    /// app has to.
    /// </summary>
    public sealed record MissingInSpecFile : RuntimeVersionRefusal;
}
