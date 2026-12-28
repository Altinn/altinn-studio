using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The contract between an app and the runtime it runs in, from <c>src/common/app-contract</c>: the image labels that
/// record a release's runtime version, which versions of the forms app library imply which runtime version, and what
/// the runtime gives a deploy of each runtime version.
/// </summary>
/// <remarks>
/// A host loads the files it was built with and passes them to <see cref="Parse"/>. An older build of a host does not
/// know a later runtime version, and says so through <see cref="RuntimeVersionRefusal.UnknownForLibrary"/> or
/// <see cref="RuntimeVersionRefusal.UnknownInSpecFile"/>.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppContract
{
    internal AppContract(
        ImageLabels imageLabels,
        ValueList<RuntimeVersionSupport> formsAppRuntimeVersions,
        ValueList<RuntimeVersionSetup> runtimeVersions
    )
    {
        ImageLabels = imageLabels;
        FormsAppRuntimeVersions = formsAppRuntimeVersions;
        RuntimeVersions = runtimeVersions;
    }

    /// <summary>The names of the labels that record a release on its image.</summary>
    public ImageLabels ImageLabels { get; }

    /// <summary>
    /// The runtime version each range of versions of the forms app library implies, in order. The ranges do not
    /// overlap, so a version of the library implies at most one runtime version.
    /// </summary>
    public ValueList<RuntimeVersionSupport> FormsAppRuntimeVersions { get; }

    /// <summary>Each runtime version and what the runtime gives its deploys, in order.</summary>
    public ValueList<RuntimeVersionSetup> RuntimeVersions { get; }

    /// <summary>The setup of a runtime version, or <c>null</c> when this contract does not know the version.</summary>
    public RuntimeVersionSetup? Find(RuntimeVersion version) =>
        RuntimeVersions.FirstOrDefault(v => v.Version == version);

    /// <summary>
    /// Reads a contract from <c>app-contract.json</c> and the files of <c>runtime-versions</c>, by their names, such as
    /// <c>9.json</c>.
    /// </summary>
    /// <exception cref="InvalidDataException">A file does not follow the contract's format.</exception>
    public static AppContract Parse(string contract, IReadOnlyDictionary<string, string> runtimeVersionFiles) =>
        AppContractParser.Parse(contract, runtimeVersionFiles);
}

/// <summary>The names of the labels that record a release, and how its image was built, on the image.</summary>
/// <param name="RuntimeVersion">The runtime version, which a release without one does not have.</param>
/// <param name="FormsAppLibraryVersion">The exact version of the forms app library, for a forms app.</param>
/// <param name="AppSpec">The <see cref="AppSpec.Record"/> of a release with a runtime version.</param>
/// <param name="FormsAppPackaging">
/// <c>default</c> on a forms app's image that Studio built with its default Dockerfile, which no other image has.
/// </param>
/// <param name="FormsAppBaseImage">The immutable reference of the forms app base image the image was built on.</param>
/// <param name="FormsAppBaseImageLine">The tag apps name for that base image, such as <c>9-11.0</c>.</param>
/// <param name="FormsAppBaseImageRevision">
/// When that base image's source was committed, in UTC as <c>yyyyMMddHHmmss</c>, which sorts within a line.
/// </param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record ImageLabels(
    string RuntimeVersion,
    string FormsAppLibraryVersion,
    string AppSpec,
    string FormsAppPackaging,
    string FormsAppBaseImage,
    string FormsAppBaseImageLine,
    string FormsAppBaseImageRevision
);

/// <summary>What the runtime gives a deploy of a runtime version.</summary>
/// <param name="Version">The runtime version.</param>
/// <param name="Ports">The ports the app listens on.</param>
/// <param name="Routes">The public paths that lead to the app's ports.</param>
/// <param name="Health">How the runtime checks the app's health.</param>
/// <param name="StartupValues">The environment variables, in the order the runtime sets them.</param>
/// <param name="RuntimeDirectory">The runtime directory's subdirectories.</param>
/// <param name="RuntimeConfiguration">The keys of runtime configuration that every app gets, in the file's order.</param>
/// <param name="FormsApp">What is there for the forms app library, which other apps can leave alone.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record RuntimeVersionSetup(
    RuntimeVersion Version,
    ValueList<Port> Ports,
    ValueList<Route> Routes,
    HealthChecks Health,
    ValueList<StartupValue> StartupValues,
    RuntimeDirectory RuntimeDirectory,
    ValueList<RuntimeConfigurationKey> RuntimeConfiguration,
    FormsAppSetup FormsApp
);

/// <summary>What a runtime version has for the forms app library.</summary>
/// <param name="ConfigurationOrder">The sources of the app's configuration, from the lowest to the highest.</param>
/// <param name="ProvisionedSecretSections">The configuration section the library reads each provisioned secret as.</param>
/// <param name="Features">What an app can turn on that needs runtime configuration, in the file's order.</param>
/// <param name="RuntimeConfiguration">The keys of runtime configuration that only the library reads.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record FormsAppSetup(
    ValueList<ConfigurationSource> ConfigurationOrder,
    ValueList<ProvisionedSecretSection> ProvisionedSecretSections,
    ValueList<Feature> Features,
    ValueList<RuntimeConfigurationKey> RuntimeConfiguration
);

/// <summary>The configuration section the forms app library reads a provisioned secret as.</summary>
/// <param name="FileName">The file in the runtime directory's provisioned secrets.</param>
/// <param name="Section">The configuration section, such as <c>MaskinportenSettings</c>.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record ProvisionedSecretSection(string FileName, string Section);

/// <summary>
/// A port the app listens on. Only apps and services in the runtime reach it, unless a <see cref="Route"/> leads to
/// it: a port is public only through a route.
/// </summary>
/// <param name="Name">The name that routes and health checks refer to it by, such as <c>http</c>.</param>
/// <param name="Number">The port number.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Port(string Name, int Number);

/// <summary>A public path that leads to one of the app's ports. The app gets the requests with the path as it is.</summary>
/// <param name="Path">The path, with <c>{org}</c> and <c>{app}</c> in it.</param>
/// <param name="Port">The name of the port.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Route(string Path, string Port);

/// <summary>How the runtime checks the app's health.</summary>
/// <param name="Startup">The runtime waits for it to pass before it starts the other checks.</param>
/// <param name="Readiness">The runtime sends the app traffic only while it passes.</param>
/// <param name="Liveness">The runtime restarts the app when it fails.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record HealthChecks(HealthCheck Startup, HealthCheck Readiness, HealthCheck Liveness);

/// <summary>A request the runtime sends to check the app's health, which passes when the app answers with success.</summary>
/// <param name="Port">The name of the port.</param>
/// <param name="Path">The path on the port, not under a route.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record HealthCheck(string Port, string Path);

/// <summary>An environment variable the runtime sets.</summary>
/// <param name="Name">The variable's name.</param>
/// <param name="Deployed">Its value in a deploy.</param>
/// <param name="LocalRun">Its value in a local run, or <c>null</c> when a local run does not set it.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record StartupValue(string Name, StartupValueSource Deployed, StartupValueSource? LocalRun);

/// <summary>
/// Where a startup value comes from. A format has the placeholders <c>{org}</c>, <c>{app}</c>, <c>{appVersion}</c> and
/// <c>{runtimeVersion}</c>. <c>{appVersion}</c> is the release's version, and <c>local</c> in a local run. In a deploy
/// it also has <c>{environment}</c>, the environment's name as <c>deployment/app.yaml</c> names it, such as
/// <c>production</c> or <c>tt02</c>, and <c>{instanceId}</c>, the id of the running instance of the app, which differs
/// between its instances.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record StartupValueSource
{
    private StartupValueSource() { }

    /// <summary>The same value everywhere.</summary>
    /// <param name="Value">The value.</param>
    public sealed record Fixed(string Value) : StartupValueSource;

    /// <summary>A value for each of some environments, and another for the rest.</summary>
    /// <param name="Values">The environments with a value of their own.</param>
    /// <param name="Otherwise">The value in every other environment.</param>
    public sealed record ByEnvironment(ValueList<EnvironmentValue> Values, string Otherwise) : StartupValueSource;

    /// <summary>A value made from the app's identity.</summary>
    /// <param name="Template">The value, with placeholders.</param>
    public sealed record Format(string Template) : StartupValueSource;

    /// <summary>OpenTelemetry resource attributes, as <c>name=value</c> pairs joined by commas.</summary>
    /// <param name="Values">The attributes, in order.</param>
    public sealed record Attributes(ValueList<ResourceAttributeTemplate> Values) : StartupValueSource;

    /// <summary>In a local run, a value studioctl chooses.</summary>
    /// <param name="Optional">Whether studioctl may leave it unset.</param>
    public sealed record Studioctl(bool Optional) : StartupValueSource;
}

/// <summary>A value for an environment.</summary>
/// <param name="Environment">The environment.</param>
/// <param name="Value">The value.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record EnvironmentValue(RuntimeEnvironment Environment, string Value);

/// <summary>An OpenTelemetry resource attribute.</summary>
/// <param name="Name">The attribute's name.</param>
/// <param name="Template">Its value, with placeholders.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record ResourceAttributeTemplate(string Name, string Template);

/// <summary>
/// The runtime directory's subdirectories, which the runtime writes for every app. The forms app library loads
/// <see cref="RuntimeConfiguration"/> and <see cref="AppSecrets"/> into its configuration, every JSON file in the order
/// of their names. It reads the files of <see cref="ProvisionedSecrets"/> that it hosts by their names, and never as
/// configuration, and loads every other JSON file there into its configuration as the settings of a service the
/// platform provisioned for the app (<see cref="ConfigurationSource.ProvisionedServices"/>).
/// </summary>
/// <param name="RuntimeConfiguration">Runtime configuration, the highest source of configuration.</param>
/// <param name="AppSecrets">The secrets from the service owner's vault that the app may read.</param>
/// <param name="ProvisionedSecrets">
/// Secrets we provision for the app. Its files are the ones the forms app library hosts. The runtime writes the
/// settings of each service it provisions for the app beside them, under a name of the service's own.
/// </param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record RuntimeDirectory(
    RuntimeSubdirectory RuntimeConfiguration,
    RuntimeSubdirectory AppSecrets,
    RuntimeSubdirectory ProvisionedSecrets
);

/// <summary>A subdirectory of the runtime directory.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Files">The files the runtime writes into it.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record RuntimeSubdirectory(string Name, ValueList<RuntimeFile> Files);

/// <summary>A file the runtime writes into the runtime directory.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Optional">Whether a deploy may lack it.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record RuntimeFile(string Name, bool Optional);

/// <summary>
/// Something an app turns on in its own files, such as eFormidling, which needs runtime configuration only when it is on.
/// </summary>
/// <param name="Name">The feature's name, such as <c>eFormidling</c>.</param>
/// <param name="OnlyIn">
/// The only environments that supply its configuration, or empty when every environment and a local run do. An app
/// that turns it on elsewhere fails its startup check.
/// </param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record Feature(string Name, ValueList<RuntimeEnvironment> OnlyIn);

/// <summary>A key of runtime configuration, which the runtime supplies and the app does not.</summary>
/// <param name="Name">The configuration key, such as <c>PlatformSettings:ApiStorageEndpoint</c>.</param>
/// <param name="Required">When the app's startup check requires it.</param>
/// <param name="AppliesWhileRunning">Whether a change reaches a running app without a restart.</param>
/// <param name="Deployed">The file of <c>runtime-config</c> that supplies it in a deploy, or <c>null</c> for none.</param>
/// <param name="LocalRun">Whether studioctl supplies it in a local run.</param>
/// <param name="UnavailableIn">The environments that do not supply it.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record RuntimeConfigurationKey(
    string Name,
    KeyRequirement Required,
    bool AppliesWhileRunning,
    RuntimeConfigurationFile? Deployed,
    bool LocalRun,
    ValueList<RuntimeEnvironment> UnavailableIn
);

/// <summary>When the startup check requires a key.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record KeyRequirement
{
    private KeyRequirement() { }

    /// <summary>Always.</summary>
    public sealed record Always : KeyRequirement;

    /// <summary>Never: the app works without it.</summary>
    public sealed record NotRequired : KeyRequirement;

    /// <summary>When the app has turned a feature on.</summary>
    /// <param name="Feature">The feature's name.</param>
    public sealed record ForFeature(string Feature) : KeyRequirement;
}

/// <summary>A file of <c>runtime-config</c> that the deploy writes.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum RuntimeConfigurationFile
{
    /// <summary><c>10-common.json</c>, the same in every environment.</summary>
    Common,

    /// <summary><c>20-environment.json</c>, for the environment.</summary>
    Environment,
}

/// <summary>A source of the app's configuration.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum ConfigurationSource
{
    /// <summary>Defaults in the app libraries.</summary>
    LibraryDefaults,

    /// <summary><c>appsettings.json</c>, then <c>appsettings.{environment}.json</c>.</summary>
    AppSettings,

    /// <summary>In development only: user secrets, then <c>appsettings.Local.json</c>.</summary>
    DevelopmentSettings,

    /// <summary>Environment variables.</summary>
    EnvironmentVariables,

    /// <summary>The command line.</summary>
    CommandLine,

    /// <summary>The app secrets in the runtime directory.</summary>
    AppSecrets,

    /// <summary>
    /// The services the platform provisioned for the app, such as a database: every JSON file in the runtime
    /// directory's provisioned secrets that the forms app library does not host, one for each service, in the order of
    /// their names.
    /// </summary>
    ProvisionedServices,

    /// <summary>The runtime configuration in the runtime directory.</summary>
    RuntimeConfiguration,
}
