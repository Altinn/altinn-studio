using System;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The runtime version of an app, which decides the setup the runtime gives it, and which accepting a release records
/// on the app's image.
/// </summary>
/// <remarks>
/// A forms app gets the runtime version the version of its library implies, since the library is what talks to the
/// runtime, and cannot set another. An app that is not a forms app sets it in <c>deployment/app.yaml</c>. The runtime never
/// infers the version again, so a runtime version that is not clear refuses the release.
/// <para>
/// It does not ask whether the release would be accepted otherwise, which <see cref="ReleaseDecision"/> adds. An
/// invalid <c>deployment/app.yaml</c> is a file whose content is not known: a forms app that has one still gets the
/// runtime version of its library, with the default spec, and an app that keeps its runtime version in the file has
/// none.
/// </para>
/// <para>
/// A developer can declare the runtime version of a forms app's library for a local run, for an app whose files do not
/// show the version, such as one that builds the library from source or references it at a floating version. The
/// declared version stands where the files cannot tell, and is refused where they say otherwise. An app with a declared
/// version is a forms app, whichever way it references the library, so what refuses a forms app refuses it too.
/// </para>
/// <para>
/// A forms app that builds the libraries from their source gets the runtime version the source declares, and a
/// developer who declares one has to declare the same. Studio has no release of such an app, so only a local run meets
/// what refuses it.
/// </para>
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record RuntimeVersionDecision
{
    private RuntimeVersionDecision() { }

    /// <summary>Decides the runtime version of an app.</summary>
    /// <param name="app">The app.</param>
    /// <param name="contract">The contract, with the runtime versions this build knows.</param>
    /// <param name="declared">
    /// The runtime version of the forms app library that a developer declares, or <c>null</c> to decide from the files
    /// alone, as a release is decided.
    /// </param>
    internal static RuntimeVersionDecision Decide(
        AppDescription app,
        AppContract contract,
        RuntimeVersion? declared = null
    )
    {
        AppSpec? spec = app.SpecFileOfApp is AppSpecFile.Present.Valid valid ? valid.Spec : null;
        bool hasSpecFile = app.SpecFileOfApp is AppSpecFile.Present;
        if (app is AppDescription.FormsApp.LibrarySource source)
        {
            return DecideLibrarySource(source, spec, contract, declared);
        }

        if (declared is { } version)
        {
            return DecideDeclared(app, spec, hasSpecFile, contract, version);
        }

        if (app.LibraryOfApp is not { } package)
        {
            return DecideOther(app, spec, hasSpecFile, contract);
        }

        RuntimeVersionDecision decision = DecideFormsApp(package, spec, hasSpecFile, contract);

        // A v9 backend with the frontend of v8 is on no runtime version, and would not work on any.
        return decision is OnRuntimeVersion && app is AppDescription.FormsApp.Inconsistent inconsistent
            ? new Refused(new RuntimeVersionRefusal.LibraryAndFrontendDisagree(package, inconsistent.FrontendVersion))
            : decision;
    }

    private static RuntimeVersionDecision DecideFormsApp(
        FormsAppLibrary package,
        AppSpec? spec,
        bool hasSpecFile,
        AppContract contract
    )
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
                return !hasSpecFile
                    ? new WithoutRuntimeVersion()
                    : new Refused(new RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions(package, first));

            // The files cannot tell which side of the first version the app is on. Without deployment/app.yaml it is
            // released without a runtime version and gets the setup v8 apps have, as an app whose version cannot be
            // read does.
            case PackageVersionRange.Side.Either when !hasSpecFile:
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

    // A forms app whose library is on the declared runtime version, as far as its files tell.
    private static RuntimeVersionDecision DecideDeclared(
        AppDescription app,
        AppSpec? spec,
        bool hasSpecFile,
        AppContract contract,
        RuntimeVersion declared
    )
    {
        if (contract.FormsAppRuntimeVersions.FirstOrDefault(r => r.Version == declared) is not { } support)
        {
            return new Refused(new RuntimeVersionRefusal.OfDeclaredVersion.Unknown(declared));
        }

        FormsAppLibrary? package = app.LibraryOfApp;
        RuntimeVersionDecision decision = package is null
            ? DecideDeclaredWithoutLibrary(spec, declared)
            : DecideDeclaredLibrary(package, spec, hasSpecFile, contract, support);

        // An app on a runtime version does not work with the frontend of v8.
        if (
            decision is OnRuntimeVersion
            && app
                is AppDescription.FormsApp
                {
                    FrontendVersion: { Major: <= AppDescription.FormsApp.LastV8FrontendMajor } frontend
                }
        )
        {
            return new Refused(
                package is null
                    ? new RuntimeVersionRefusal.OfDeclaredVersion.FrontendOfV8(declared, frontend)
                    : new RuntimeVersionRefusal.LibraryAndFrontendDisagree(package, frontend)
            );
        }

        return decision;
    }

    // The files show no Altinn.App package whose version can be read: the app references the library's projects, a
    // version that cannot be resolved, or no package at all.
    private static RuntimeVersionDecision DecideDeclaredWithoutLibrary(AppSpec? spec, RuntimeVersion declared) =>
        spec?.RuntimeVersion is { } inSpecFile
            ? new Refused(new RuntimeVersionRefusal.OfDeclaredVersion.SetInSpecFile(declared, inSpecFile))
            : new OnRuntimeVersion(declared, spec ?? AppSpec.Default);

    private static RuntimeVersionDecision DecideDeclaredLibrary(
        FormsAppLibrary package,
        AppSpec? spec,
        bool hasSpecFile,
        AppContract contract,
        RuntimeVersionSupport support
    )
    {
        if (spec?.RuntimeVersion is { } inSpecFile)
        {
            return new Refused(new RuntimeVersionRefusal.SetByFormsApp(package, inSpecFile));
        }

        SemanticVersion first = contract.FormsAppRuntimeVersions[0].FromFor(package);
        if (package.Versions.RelativeTo(first) == PackageVersionRange.Side.Below)
        {
            return new Refused(
                hasSpecFile
                    ? new RuntimeVersionRefusal.SpecFileBeforeRuntimeVersions(package, first)
                    : new RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibrary(support.Version, package, null)
            );
        }

        // One version gives one runtime version, which the declared one has to be.
        if (package.SemanticVersion is { } version)
        {
            if (
                contract.FormsAppRuntimeVersions.FirstOrDefault(r => r.IsImplementedBy(package, version))
                is not { } range
            )
            {
                return new Refused(new RuntimeVersionRefusal.UnknownForLibrary(package));
            }

            return range.Version == support.Version
                ? new OnRuntimeVersion(support.Version, spec ?? AppSpec.Default)
                : new Refused(
                    new RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibrary(support.Version, package, range.Version)
                );
        }

        // A range cannot tell which version NuGet restores, such as *-* from a local feed, but it has to hold one of
        // the declared runtime version.
        return package.Versions.Holds(support.FromFor(package), support.Before)
            ? new OnRuntimeVersion(support.Version, spec ?? AppSpec.Default)
            : new Refused(new RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibrary(support.Version, package, null));
    }

    // A forms app on the libraries' source, which declares its runtime version.
    private static RuntimeVersionDecision DecideLibrarySource(
        AppDescription.FormsApp.LibrarySource app,
        AppSpec? spec,
        AppContract contract,
        RuntimeVersion? declared
    )
    {
        RuntimeVersion inProject = app.RuntimeVersion;
        if (declared is { } named)
        {
            if (contract.FormsAppRuntimeVersions.FirstOrDefault(r => r.Version == named) is null)
            {
                return new Refused(new RuntimeVersionRefusal.OfDeclaredVersion.Unknown(named));
            }

            if (named != inProject)
            {
                return new Refused(new RuntimeVersionRefusal.OfDeclaredVersion.NotOfLibraryProject(named, inProject));
            }
        }

        if (contract.FormsAppRuntimeVersions.FirstOrDefault(r => r.Version == inProject) is null)
        {
            return new Refused(new RuntimeVersionRefusal.OfLibraryProject.Unknown(inProject));
        }

        if (spec?.RuntimeVersion is { } inSpecFile)
        {
            return new Refused(new RuntimeVersionRefusal.OfLibraryProject.SetInSpecFile(inProject, inSpecFile));
        }

        return app.FrontendVersion is { Major: <= AppDescription.FormsApp.LastV8FrontendMajor } frontend
            ? new Refused(new RuntimeVersionRefusal.OfLibraryProject.FrontendOfV8(inProject, frontend))
            : new OnRuntimeVersion(inProject, spec ?? AppSpec.Default);
    }

    // An app without Altinn.App.
    private static RuntimeVersionDecision DecideOther(
        AppDescription app,
        AppSpec? spec,
        bool hasSpecFile,
        AppContract contract
    )
    {
        if (!hasSpecFile)
        {
            return new WithoutRuntimeVersion();
        }

        if (app is AppDescription.FormsApp formsApp)
        {
            return new Refused(new RuntimeVersionRefusal.LibraryVersionUnknown(formsApp.LibraryReference));
        }

        if (spec is null)
        {
            return new Refused(new RuntimeVersionRefusal.SpecFileNotValid());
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

    /// <summary>
    /// <c>deployment/app.yaml</c> of an app that is not a forms app is not valid, so its runtime version is not known.
    /// A release is refused for the file first, so only a host that asks for the runtime version alone sees this.
    /// </summary>
    public sealed record SpecFileNotValid : RuntimeVersionRefusal;

    /// <summary>
    /// Why the runtime version a developer declares for a local run is refused. Only a local run declares one, so a
    /// release never meets these.
    /// </summary>
    public abstract record OfDeclaredVersion : RuntimeVersionRefusal
    {
        private OfDeclaredVersion(RuntimeVersion declared)
        {
            Declared = declared;
        }

        /// <summary>The runtime version declared.</summary>
        public RuntimeVersion Declared { get; }

        /// <summary>The declared runtime version is not one this build knows.</summary>
        /// <param name="Declared">The runtime version declared.</param>
        public sealed record Unknown(RuntimeVersion Declared) : OfDeclaredVersion(Declared);

        /// <summary>The version of the library the app references is not on the declared runtime version.</summary>
        /// <param name="Declared">The runtime version declared.</param>
        /// <param name="Library">The library the app references.</param>
        /// <param name="Implied">
        /// The runtime version the library's version implies, or <c>null</c> when it implies none or the reference is
        /// a range that holds no version of the declared one.
        /// </param>
        public sealed record NotOfLibrary(RuntimeVersion Declared, FormsAppLibrary Library, RuntimeVersion? Implied)
            : OfDeclaredVersion(Declared);

        /// <summary>
        /// The app builds the libraries from their source, which declares another runtime version.
        /// </summary>
        /// <param name="Declared">The runtime version declared.</param>
        /// <param name="InProject">The runtime version the libraries' source declares.</param>
        public sealed record NotOfLibraryProject(RuntimeVersion Declared, RuntimeVersion InProject)
            : OfDeclaredVersion(Declared);

        /// <summary>
        /// <c>deployment/app.yaml</c> sets <c>spec.runtimeVersion</c>, which only an app that is not a forms app sets,
        /// beside the declared runtime version of the app's library.
        /// </summary>
        /// <param name="Declared">The runtime version declared.</param>
        /// <param name="InSpecFile">The runtime version the file sets.</param>
        public sealed record SetInSpecFile(RuntimeVersion Declared, RuntimeVersion InSpecFile)
            : OfDeclaredVersion(Declared);

        /// <summary>
        /// The index page loads an app frontend that goes with v8, so the app would not work on the declared runtime
        /// version.
        /// </summary>
        /// <param name="Declared">The runtime version declared.</param>
        /// <param name="Frontend">The app frontend the index page loads.</param>
        public sealed record FrontendOfV8(RuntimeVersion Declared, AppFrontendVersion Frontend)
            : OfDeclaredVersion(Declared);
    }

    /// <summary>
    /// Why the runtime version of a forms app that builds the libraries from their source is refused, with the runtime
    /// version the source declares. Studio has no release of such an app, so only a local run meets these.
    /// </summary>
    public abstract record OfLibraryProject : RuntimeVersionRefusal
    {
        private OfLibraryProject(RuntimeVersion inProject)
        {
            InProject = inProject;
        }

        /// <summary>The runtime version the libraries' source declares.</summary>
        public RuntimeVersion InProject { get; }

        /// <summary>The libraries' source declares a runtime version this build does not know.</summary>
        /// <param name="InProject">The runtime version the libraries' source declares.</param>
        public sealed record Unknown(RuntimeVersion InProject) : OfLibraryProject(InProject);

        /// <summary>
        /// <c>deployment/app.yaml</c> sets <c>spec.runtimeVersion</c>, which only an app that is not a forms app sets.
        /// </summary>
        /// <param name="InProject">The runtime version the libraries' source declares.</param>
        /// <param name="InSpecFile">The runtime version the file sets.</param>
        public sealed record SetInSpecFile(RuntimeVersion InProject, RuntimeVersion InSpecFile)
            : OfLibraryProject(InProject);

        /// <summary>
        /// The index page loads an app frontend that goes with v8, so the app would not work on the runtime version
        /// the source declares.
        /// </summary>
        /// <param name="InProject">The runtime version the libraries' source declares.</param>
        /// <param name="Frontend">The app frontend the index page loads.</param>
        public sealed record FrontendOfV8(RuntimeVersion InProject, AppFrontendVersion Frontend)
            : OfLibraryProject(InProject);
    }
}
