using System;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The runtime version of a release of an app, which accepting the release gives it and records on the app's image.
/// </summary>
/// <remarks>
/// A forms app gets the runtime version the version of its library implies, since the library is what talks to the
/// runtime, and cannot set another. An app that is not a forms app sets it in <c>deployment/app.yaml</c>. The runtime never
/// infers the version again, so a runtime version that is not clear refuses the release.
/// </remarks>
internal abstract record RuntimeVersionDecision
{
    private RuntimeVersionDecision() { }

    /// <summary>
    /// Decides the runtime version of a release of an app whose <c>deployment/app.yaml</c> is not invalid.
    /// </summary>
    /// <param name="app">The app.</param>
    /// <param name="contract">The contract, with the runtime versions this build knows.</param>
    public static RuntimeVersionDecision Decide(AppDescription app, AppContract contract)
    {
        AppSpec? spec = app.SpecFileOfApp is AppSpecFile.Present.Valid valid ? valid.Spec : null;
        if (app.LibraryOfApp is not { } package)
        {
            return DecideOther(app, spec, contract);
        }

        RuntimeVersionDecision decision = DecideFormsApp(package, spec, contract);

        // A v9 backend with the frontend of v8 is on no runtime version, and would not work on any.
        return decision is OnRuntimeVersion && app is AppDescription.FormsApp.Inconsistent inconsistent
            ? new Refused(new RuntimeVersionRefusal.LibraryAndFrontendDisagree(package, inconsistent.FrontendVersion))
            : decision;
    }

    private static RuntimeVersionDecision DecideFormsApp(FormsAppLibrary package, AppSpec? spec, AppContract contract)
    {
        if (spec?.RuntimeVersion is { } declared)
        {
            return new Refused(new RuntimeVersionRefusal.SetByFormsApp(package, declared));
        }

        // The contract's ranges are in order, and there is at least one, so the first range starts at the first version
        // that implements a runtime version.
        SemanticVersion first = contract.FormsAppRuntimeVersions[0].FromFor(package);
        switch (package.Versions.RelativeTo(first))
        {
            case PackageVersionRange.Side.Below:
                return spec is null
                    ? new WithoutRuntimeVersion()
                    : new Refused(new RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions(package, first));

            // The files cannot tell which side of the first version the app is on. Without deployment/app.yaml it is
            // released without a runtime version and gets the setup v8 apps have, as an app whose version cannot be
            // read does.
            case PackageVersionRange.Side.Either when spec is null:
                return new WithoutRuntimeVersion();
        }

        if (package.SemanticVersion is not { } version)
        {
            return new Refused(new RuntimeVersionRefusal.LibraryVersionNotExact(package));
        }

        if (contract.FormsAppRuntimeVersions.FirstOrDefault(r => r.IsImplementedBy(package, version)) is { } range)
        {
            return new OnRuntimeVersion(range.Version, spec ?? AppSpec.Default);
        }

        return new Refused(new RuntimeVersionRefusal.UnknownForLibrary(package));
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
            return new Refused(new RuntimeVersionRefusal.LibraryVersionUnknown(formsApp.LibraryReference));
        }

        if (spec.RuntimeVersion is not { } declared)
        {
            return new Refused(new RuntimeVersionRefusal.MissingInSpecFile());
        }

        return contract.Find(declared) is null
            ? new Refused(new RuntimeVersionRefusal.UnknownInSpecFile(declared))
            : new OnRuntimeVersion(declared, spec);
    }

    /// <summary>The release has a runtime version, and gets its setup.</summary>
    /// <param name="Version">The runtime version.</param>
    /// <param name="Spec">The app spec, which is <see cref="AppSpec.Default"/> for an app without the file.</param>
    public sealed record OnRuntimeVersion(RuntimeVersion Version, AppSpec Spec) : RuntimeVersionDecision;

    /// <summary>The release has no runtime version, and gets the setup v8 apps have.</summary>
    public sealed record WithoutRuntimeVersion : RuntimeVersionDecision;

    /// <summary>The release is refused, since the runtime version is not clear.</summary>
    /// <param name="Refusal">Why.</param>
    public sealed record Refused(RuntimeVersionRefusal Refusal) : RuntimeVersionDecision;
}

/// <summary>
/// Why the runtime version of a release is not clear, with what explains it. A host words it for its users.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record RuntimeVersionRefusal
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
