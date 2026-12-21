using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// What a v8 app's <c>deployment</c> folder asks of the runtime: its values files and the IngressRoute in
/// <c>deployment/templates</c>, as the deploy pipeline applies them to the app chart. It gives the
/// <c>deployment/app.yaml</c> settings that carry them over to v9, and what became of each setting.
/// </summary>
/// <remarks>
/// The pipeline merges <c>values.yaml</c> with <c>values.&lt;environment&gt;.yaml</c> for each environment, and
/// reads each file with its settings at the top or under <c>deployment</c>. So the settings of an environment are
/// those of the merged files, and an environment in the spec sets what differs from <c>values.yaml</c>.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Deployment
{
    /// <summary>The values file that every environment reads.</summary>
    public const string ValuesFile = "deployment/values.yaml";

    /// <summary>Where the values files are.</summary>
    public const string ValuesFiles = "deployment/values*.yaml";

    /// <summary>Where the chart's own templates are, which the pipeline reads one IngressRoute from.</summary>
    public const string Templates = "deployment/templates/*";

    /// <summary>The volume that has the service owner's Key Vault credentials.</summary>
    public const string AppSettingsSecret = "altinn-appsettings-secret";

    private V8Deployment(
        AppSpec spec,
        bool mountsAppSettingsSecret,
        IEnumerable<V8Setting> settings,
        IEnumerable<string> serviceOwnerHosts
    )
    {
        Spec = spec;
        MountsAppSettingsSecret = mountsAppSettingsSecret;
        Settings = [.. settings];
        ServiceOwnerHosts = [.. serviceOwnerHosts];
    }

    /// <summary>
    /// The spec that carries the settings over, without secrets, which the app's code decides. It sets only what the
    /// files set, so that the runtime's default applies to the rest.
    /// </summary>
    public AppSpec Spec { get; }

    /// <summary>Whether a values file mounts <see cref="AppSettingsSecret"/>, which v8 apps read Key Vault with.</summary>
    public bool MountsAppSettingsSecret { get; }

    /// <summary>Each setting in the files, with what became of it, in the order of the files and their lines.</summary>
    public ValueList<V8Setting> Settings { get; }

    /// <summary>
    /// The hosts of the service owner's other names, such as <c>example-owner.apps.altinn.no</c>, that a route that
    /// carries over leads to, in order. Such a route leads only to the app's own path, which v9 serves on each of the
    /// service owner's names for every app of the service owner, so the spec has none of them.
    /// </summary>
    public ValueList<string> ServiceOwnerHosts { get; }

    /// <summary>
    /// Whether everything in the file is carried over or left out, so that v9 does what it asked for, and nothing a
    /// person has to act on is left.
    /// </summary>
    public bool IsCarriedOver(AppPath file) =>
        Settings.All(s => s.File != file || s.Outcome is not V8SettingOutcome.NotApplied);

    /// <summary>
    /// Reads the files. A values file that is not named for an environment, such as <c>values.prod.yaml</c>, is
    /// one no deploy reads.
    /// </summary>
    /// <param name="app">
    /// The app, whose own host, path and Service a route can lead to. Without it, no route is carried over.
    /// </param>
    /// <param name="values">The values files, at their paths.</param>
    /// <param name="templates">The files in <c>deployment/templates</c>, at their paths.</param>
    public static V8Deployment Read(
        AppIdentifier? app,
        IEnumerable<(AppPath Path, YamlDocument Document)> values,
        IEnumerable<(AppPath Path, YamlDocument Document)> templates
    )
    {
        var files = values.ToList();
        var settings = new List<V8Setting>();

        AppPath baseFile = AppPath.Parse(ValuesFile);
        YamlNode.Mapping shared = Normalized(files.FirstOrDefault(f => f.Path == baseFile).Document);
        var routeReader = new V8RouteReader(app);
        foreach ((AppPath path, YamlDocument document) in templates.OrderBy(t => t.Path.Value, StringComparer.Ordinal))
        {
            routeReader.ReadTemplate(path, document.Root);
        }

        V8ValuesReader.Result sharedResult = V8ValuesReader.Read(shared, routeReader);
        bool mounts = sharedResult.MountsAppSettingsSecret;
        if (files.Any(f => f.Path == baseFile))
        {
            settings.AddRange(sharedResult.Outcomes(baseFile, shared));
        }

        var environments = new List<EnvironmentSettings>();
        var routes = new Dictionary<RuntimeEnvironment, AppRoutes>(sharedResult.Routes);
        foreach ((AppPath path, YamlDocument document) in files.OrderBy(f => f.Path.Value, StringComparer.Ordinal))
        {
            if (path == baseFile)
            {
                continue;
            }

            YamlNode.Mapping own = Normalized(document);
            if (EnvironmentOf(path) is not { } environment)
            {
                settings.AddRange(
                    Leaves(own, string.Empty)
                        .Select(l => new V8Setting(path, l.Key, l.Node.Line, V8SettingOutcome.NoEffect, null))
                );
                continue;
            }

            V8ValuesReader.Result result = V8ValuesReader.Read(V8Values.Merge(shared, own), routeReader);
            if (result.Routes.TryGetValue(environment, out AppRoutes? ownRoutes))
            {
                routes[environment] = ownRoutes;
            }
            else
            {
                routes.Remove(environment);
            }

            mounts |= result.MountsAppSettingsSecret;
            settings.AddRange(result.Outcomes(path, own));
            if (Differences(environment, sharedResult.Settings, result.Settings) is { } differs)
            {
                environments.Add(differs);
            }
        }

        settings.AddRange(routeReader.Outcomes);
        foreach (KeyValuePair<RuntimeEnvironment, AppRoutes> route in routes)
        {
            int index = environments.FindIndex(e => e.Environment == route.Key);
            if (index < 0)
            {
                environments.Add(new EnvironmentSettings(route.Key, null, null, null) { Routes = route.Value });
            }
            else
            {
                environments[index] = environments[index] with { Routes = route.Value };
            }
        }

        var spec = new AppSpec(
            null,
            sharedResult.Settings,
            [.. environments.OrderBy(e => e.Environment.RegistryName, StringComparer.Ordinal)]
        );
        return new V8Deployment(
            spec,
            mounts,
            settings.OrderBy(s => s.File.Value, StringComparer.Ordinal).ThenBy(s => s.Line),
            routeReader.ServiceOwnerHosts
        );
    }

    // The settings of the file, at the top as the pipeline reads them: those under deployment, and those at the top
    // in their place.
    private static YamlNode.Mapping Normalized(YamlDocument? document)
    {
        if (document?.Root is not YamlNode.Mapping root)
        {
            return YamlNode.Mapping.Empty;
        }

        var top = new YamlNode.Mapping(root.Fields.Where(f => f.Name != "deployment"), root.Line);
        return root["deployment"] is YamlNode.Mapping nested ? V8Values.Merge(nested, top) : top;
    }

    // The environment a file is for, from values.<environment>.yaml, or null for another name.
    private static RuntimeEnvironment? EnvironmentOf(AppPath path)
    {
        string name = path.Value.Substring(path.Value.LastIndexOf('/', StringComparison.Ordinal) + 1);
        if (!name.StartsWith("values.", StringComparison.Ordinal) || !name.EndsWith(".yaml", StringComparison.Ordinal))
        {
            return null;
        }

        string environment = name.Substring("values.".Length, name.Length - "values..yaml".Length);
        return
            environment != "prod"
            && environment.All(c => AsciiText.IsLetterOrDigit(c) || c == '-')
            && RuntimeEnvironment.TryParse(environment, out RuntimeEnvironment parsed)
            ? parsed
            : null;
    }

    // What the environment sets differently from the shared settings, or null when it sets nothing differently. The
    // spec replaces each setting as a whole, so a setting that differs is there in full.
    private static EnvironmentSettings? Differences(
        RuntimeEnvironment environment,
        DeploymentSettings shared,
        DeploymentSettings own
    )
    {
        T? Differs<T>(T? left, T? right)
            where T : class => Equals(left, right) ? null : right;

        HealthCheckTimings? checks = null;
        if (!Equals(shared.Health, own.Health))
        {
            checks = new HealthCheckTimings(
                Differs(shared.Health?.Startup, own.Health?.Startup),
                Differs(shared.Health?.Readiness, own.Health?.Readiness),
                Differs(shared.Health?.Liveness, own.Health?.Liveness)
            );
        }

        var differs = new EnvironmentSettings(
            environment,
            Differs(shared.Scaling.Horizontal, own.Scaling.Horizontal),
            Differs(shared.Scaling.Vertical, own.Scaling.Vertical),
            null
        )
        {
            Identity = Differs(shared.Identity, own.Identity),
            Routes = Differs(shared.Routes, own.Routes),
            Health = checks,
            Shutdown = Differs(shared.Shutdown, own.Shutdown),
        };
        return differs == new EnvironmentSettings(environment, null, null, null) ? null : differs;
    }

    // The values the settings are made of: each value that is not a mapping, and each empty mapping, by its path of
    // keys joined with dots.
    internal static IEnumerable<(string Key, YamlNode Node)> Leaves(YamlNode node, string key)
    {
        if (node is YamlNode.Mapping { Fields.Count: > 0 } mapping)
        {
            return mapping.Fields.SelectMany(f => Leaves(f.Value, key.Length == 0 ? f.Name : key + "." + f.Name));
        }

        return [(key, node)];
    }

    // A whole number in a value, as Helm reads one.
    internal static int? Integer(YamlNode? node) =>
        node is YamlNode.Scalar { Kind: YamlScalarKind.WholeNumber } scalar
        && int.TryParse(scalar.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value
            : null;
}

/// <summary>A setting in a v8 app's deployment folder, and what became of it in v9.</summary>
/// <param name="File">The file it is in.</param>
/// <param name="Key">Its keys from the top, as the pipeline reads them, joined with dots.</param>
/// <param name="Line">The line it is on.</param>
/// <param name="Outcome">What became of it.</param>
/// <param name="Reason">Why v9 does not apply it, when it does not.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record V8Setting(AppPath File, string Key, int Line, V8SettingOutcome Outcome, V8SettingReason? Reason);

/// <summary>What became of a setting of a v8 app's deployment folder.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum V8SettingOutcome
{
    /// <summary><c>deployment/app.yaml</c> has it.</summary>
    Carried,

    /// <summary>v9 does what it asks for anyway, so it is left out.</summary>
    LeftOut,

    /// <summary>The v8 chart never read it, so it had no effect, and is left out.</summary>
    NoEffect,

    /// <summary>v9 does not apply it. A person decides what to do instead.</summary>
    NotApplied,
}

/// <summary>Why v9 does not apply a setting.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum V8SettingReason
{
    /// <summary>
    /// The app runs as a service account the service owner made. v9 runs it as its own, and takes the client id of a
    /// workload identity in <c>identity.azure.clientId</c>.
    /// </summary>
    ServiceAccount,

    /// <summary>A label on the app's pods. v9 sets the labels.</summary>
    PodLabel,

    /// <summary>An annotation on the app's pods. v9 sets the annotations.</summary>
    PodAnnotation,

    /// <summary>An annotation on the app's service account other than a workload identity's client id.</summary>
    ServiceAccountAnnotation,

    /// <summary>Environment variables for the app. v9 apps read configuration from their files.</summary>
    EnvironmentVariables,

    /// <summary>A volume or mount that v9 does not give the app.</summary>
    Volume,

    /// <summary>How fast autoscaling adds and removes replicas, which v9 decides.</summary>
    AutoscalingBehavior,

    /// <summary>
    /// A route that <c>routes</c> does not have: to another service, by another rule, or under another path than the
    /// app's own on another name of its service owner.
    /// </summary>
    Route,

    /// <summary>An amount of CPU or memory that <c>deployment/app.yaml</c> does not take.</summary>
    Quantity,

    /// <summary>A limit of CPU or memory. v9 sets none from the app.</summary>
    Limit,

    /// <summary>
    /// A time to stop that leaves the app none of its own, since the network proxy has the last
    /// <see cref="Shutdown.ProxySeconds"/> of it.
    /// </summary>
    ShutdownTime,

    /// <summary>A value that is not one the setting takes in <c>deployment/app.yaml</c>.</summary>
    Value,

    /// <summary>
    /// A health check that waits longer before it starts than the startup check gives the app. v9 holds the other
    /// checks off until the startup check passes.
    /// </summary>
    InitialDelay,

    /// <summary>A setting of the runtime that v9 decides, set to something else than v9 does.</summary>
    Runtime,
}
