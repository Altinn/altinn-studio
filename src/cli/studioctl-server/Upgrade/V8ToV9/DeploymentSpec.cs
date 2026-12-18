using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Writes <c>deployment/app.yaml</c> from what the v8 app's <c>deployment</c> folder asks of the runtime, and from the
/// Key Vault secrets its code reads. v9 reads only <c>deployment/app.yaml</c>, so without it the app silently loses
/// what its values files set.
/// </summary>
/// <remarks>
/// <para>
/// A values file goes when v9 does all it asked for, and so does the IngressRoute in <c>deployment/templates</c>. When
/// none is left, the rest of the folder's Helm chart goes too. A file with a setting v9 does not apply stays, and the
/// upgrade says what to do instead. An app that has <c>deployment/app.yaml</c> keeps what it sets there.
/// </para>
/// <para>
/// The secrets are the shared ones the code read through <c>ISecretsClient</c> before the upgrade, by their names in
/// the vault, own secrets too, since a later migration rewrites those calls to configuration. A name the code works
/// out, or a Key Vault configuration provider, reads any secret, so the app gets all of them.
/// </para>
/// </remarks>
internal sealed class DeploymentSpec : IMigration
{
    public const string MigrationId = "deployment.appYaml";

    private const string SecretsClient = "Altinn.App.Core.Internal.Secrets.ISecretsClient";

    // The methods of ISecretsClient that read a secret by its name. A certificate is a secret of the same name.
    private static readonly string[] _byName = ["GetSecretAsync", "GetCertificateAsync"];

    // What reads every secret in the vault: ISecretsClient's client of the vault, the Key Vault configuration providers
    // of the app library and of Microsoft, an app's own helper of the fleet's, and the Azure SDK's client.
    private static readonly string[] _whole =
    [
        "GetKeyVaultClient",
        "AddAzureKeyVaultAsConfigProvider",
        "AddAzureKeyVault",
        "UseAzureKeyVault",
        "SecretClient",
    ];

    internal static readonly AppFileSet<YamlDocument> Values = new(V8Deployment.ValuesFiles, YamlDocument.TryParse);
    internal static readonly AppFileSet<YamlDocument> Templates = new(V8Deployment.Templates, YamlDocument.TryParse);
    internal static readonly AppFile<AppSpecDocument> Spec = new(AppPaths.Spec, AppSpecDocument.TryParse);

    // The rest of the Helm chart the deployment folder of a v8 app is.
    internal static readonly ValueList<RawFiles> Chart =
    [
        new("deployment/Chart.yaml"),
        new("deployment/.helmignore"),
        new("deployment/requirements.yaml"),
        new("deployment/requirements.lock"),
        new("deployment/charts/**/*"),
    ];

    /// <summary>Given each spec the migration writes to <c>deployment/app.yaml</c>, as it decided it.</summary>
    internal Action<AppSpec>? Wrote { get; init; }

    public string Id => MigrationId;
    public string Name => "deployment/app.yaml";
    public string CleanMessage => "The app sets nothing in deployment/values*.yaml that v9 does not do by default";

    public void Define(MigrationBuilder migration)
    {
        var values = migration.Edits(Values);
        var templates = migration.Edits(Templates);
        var spec = migration.Edits(Spec);
        var chart = Chart.Select(migration.Edits).ToList();
        var metadata = migration.Reads(FormsAppFiles.Metadata);
        var code = migration.ReadsSource(V8Code.Files);
        migration.Runs(run =>
        {
            var valuesFiles = run.Open(values);
            var templateFiles = run.Open(templates);
            var existing = run.Open(spec);
            if (existing?.Document.File is AppSpecFile.Present.Invalid)
            {
                if (valuesFiles.Count > 0)
                    run.Report(
                        Finding.Manual(
                            "v9.deployment.appYamlInvalid",
                            $"{AppPaths.Spec} is not valid, so the upgrade did not carry over deployment/values*.yaml. Correct it and run the upgrade again.",
                            [new Evidence(existing.Path)]
                        )
                    );
                return;
            }

            AppIdentifier? app = AppOf(run.Read(metadata));
            var deployment = V8Deployment.Read(
                app,
                valuesFiles.Select(f => (f.Path, f.Document)),
                templateFiles.Select(f => (f.Path, f.Document))
            );
            var secrets = SecretsOf(run.Read(code), deployment.MountsAppSettingsSecret);
            var fromValues = deployment.Spec.WithSecrets(secrets?.Access);
            var current = (existing?.Document.File as AppSpecFile.Present.Valid)?.Spec;
            var result = current is null ? fromValues : current.AddingFrom(fromValues);

            if (result != (current ?? AppSpec.Default))
            {
                if (existing is null)
                    run.Create(spec, TextContent.From(AppSpecWriter.Write(result)));
                else
                    AppSpecWriter.Replace(existing.Edit, result);
                Wrote?.Invoke(result);
                run.Report(Written(result, current, existing?.Path ?? AppPath.Parse(AppPaths.Spec)));
            }

            // The names are listed only when app.yaml had no secrets of its own, so they are reported only then.
            if (secrets is not null && (secrets.Access is not SecretAccess.Named || current?.Settings.Secrets is null))
                run.Report(secrets.Finding);
            ReportSettings(run, deployment, app);
            ReportServiceOwnerHosts(run, deployment, app);
            RemoveCarriedOver(run, deployment, valuesFiles, templateFiles, chart);
        });
    }

    private static AppIdentifier? AppOf(ReadFile<FormsApplicationMetadataDocument>? metadata) =>
        metadata is not null
        && new V9ApplicationMetadataParser(metadata.Document).TryParseApplication(out var application, out _)
        && AppIdentifier.TryParse(application.Id.Org, application.Id.App, out var app)
            ? app
            : null;

    private static Finding Written(AppSpec result, AppSpec? before, AppPath path)
    {
        var settings = string.Join(", ", Fields(result).Except(before is null ? [] : Fields(before)));
        return before is null
            ? Finding.Changed(
                "v9.deployment.appYaml",
                $"Wrote {path} with {settings}, which v9 reads in place of deployment/values*.yaml.",
                [new Evidence(path)]
            )
            : Finding.Changed(
                "v9.deployment.appYaml",
                $"Added {settings} to {path} from deployment/values*.yaml. What {path} already set is kept.",
                [new Evidence(path)]
            );
    }

    // The settings a spec has, by their fields in the file, for a person to read.
    private static IEnumerable<string> Fields(AppSpec spec)
    {
        IEnumerable<string> Of(string prefix, DeploymentSettings settings) =>
            new (string Name, object? Value)[]
            {
                ("scaling.horizontal", settings.Scaling.Horizontal),
                ("scaling.vertical", settings.Scaling.Vertical),
                ("secrets", settings.Secrets),
                ("identity", settings.Identity),
                ("routes", settings.Routes),
                ("health", settings.Health),
                ("shutdown", settings.Shutdown),
            }
                .Where(field => field.Value is not null)
                .Select(field => prefix + field.Name);

        return Of("", spec.Settings)
            .Concat(
                spec.Environments.SelectMany(e =>
                    Of(
                        $"environments.{e.Environment.RegistryName}.",
                        new DeploymentSettings(new Scaling(e.Horizontal, e.Vertical), e.Secrets)
                        {
                            Identity = e.Identity,
                            Routes = e.Routes,
                            Health = e.Health,
                            Shutdown = e.Shutdown,
                        }
                    )
                )
            )
            .Distinct(StringComparer.Ordinal);
    }

    private static void ReportSettings(MigrationRun run, V8Deployment deployment, AppIdentifier? app)
    {
        foreach (var file in deployment.Settings.GroupBy(s => s.File))
        {
            var noEffect = file.Where(s => s.Outcome == V8SettingOutcome.NoEffect).ToList();
            if (noEffect.Count > 0)
                run.Report(
                    Finding.Info(
                        "v9.deployment.noEffect",
                        $"Left out {string.Join(", ", noEffect.Select(s => s.Key))} of {file.Key}: the v8 app chart never read "
                            + "them, so they had no effect. For a setting of autoscaling, see scaling.horizontal in "
                            + $"{AppPaths.Spec}.",
                        [.. noEffect.Select(s => new Evidence(s.File, s.Line, s.Key))]
                    )
                );

            foreach (var setting in file.Where(s => s.Outcome == V8SettingOutcome.NotApplied))
                run.Report(NotApplied(setting, app));
        }
    }

    // The routes to the app's own path on other names of its service owner, which v9 serves for every app of the service
    // owner when Studio's deploy has the names.
    private static void ReportServiceOwnerHosts(MigrationRun run, V8Deployment deployment, AppIdentifier? app)
    {
        if (deployment.ServiceOwnerHosts.Count == 0)
            return;
        var path = app is { } id ? $"/{id.Org}/{id.App}/" : "/<org>/<app>/";
        var hosts = string.Join(", ", deployment.ServiceOwnerHosts);
        run.Report(
            Finding.Info(
                "v9.deployment.serviceOwnerHosts",
                $"Left out the routes to {path} on {hosts}: Studio serves each other name of a service owner for all "
                    + "its apps, on each app's own path. If the app does not answer there on v9, ask Altinn Studio to "
                    + "add the name for the service owner.",
                [
                    .. deployment
                        .Settings.Where(s =>
                            s.Key is "spec.routes" or "customIngressRoutes"
                            && s.Outcome is V8SettingOutcome.Carried or V8SettingOutcome.LeftOut
                        )
                        .Select(s => new Evidence(s.File, s.Line, s.Key)),
                ]
            )
        );
    }

    private static Finding NotApplied(V8Setting setting, AppIdentifier? app)
    {
        var account = app is { } id ? $"{id.Org}-{id.App}-deployment" : "<org>-<app>-deployment";
        var (manual, instead) = setting.Reason switch
        {
            V8SettingReason.ServiceAccount => (
                true,
                $"v9 runs the app as its own service account, {account}. To call Azure as the same identity, give the "
                    + $"identity a federated credential for system:serviceaccount:default:{account}, and set "
                    + $"identity.azure.clientId in {AppPaths.Spec} to its client id."
            ),
            V8SettingReason.PodLabel => (
                false,
                "v9 sets the labels of the app's pods, and has no setting for this one."
            ),
            V8SettingReason.PodAnnotation => (
                false,
                "v9 sets the annotations of the app's pods, and has no setting for this one."
            ),
            V8SettingReason.ServiceAccountAnnotation => (
                false,
                $"v9 annotates the app's service account only with the client id in identity.azure.clientId in {AppPaths.Spec}."
            ),
            V8SettingReason.EnvironmentVariables => (
                false,
                "v9 apps read their configuration from their files. Move the values to App/appsettings.json."
            ),
            V8SettingReason.Volume => (
                true,
                "v9 mounts only its runtime directory and the data protection keys into the app. The app gets its "
                    + $"secrets through configuration, and the vault's shared secrets it reads are in secrets in {AppPaths.Spec}."
            ),
            V8SettingReason.AutoscalingBehavior => (
                false,
                "v9 decides how fast autoscaling adds and removes replicas, as the v8 app chart does by default. "
                    + $"{AppPaths.Spec} sets the number of replicas and the CPU use to aim for, in "
                    + "scaling.horizontal.autoscaling."
            ),
            V8SettingReason.Route => (
                true,
                $"{AppPaths.Spec} takes routes to the app's own service under other paths on its service owner's host, "
                    + $"in routes.paths, outside {(app is { } owner ? AppRoutes.AppsPath(owner.Org) : "/<org>/")}, "
                    + $"where each app of the service owner answers under its own path, and outside "
                    + $"{string.Join(" and ", AppRoutes.RuntimePaths)}, which the runtime answers under. On another "
                    + "name of its service owner, v9 serves only the app's own path, for every app of the service owner."
            ),
            V8SettingReason.Quantity => (
                false,
                $"{AppPaths.Spec} takes CPU in cores or millicores above 0, such as 0.5 or 250m, and memory in Mi or Gi, "
                    + "in scaling.vertical.fixed."
            ),
            V8SettingReason.Limit => (
                false,
                "v9 sets no limit of CPU or memory from the app. scaling.vertical.fixed in "
                    + $"{AppPaths.Spec} sets what each replica is guaranteed, which the upgrade took from the requests."
            ),
            V8SettingReason.ShutdownTime => (
                false,
                $"v9 gives the app shutdown.timeoutSeconds in {AppPaths.Spec} to stop, and the network proxy "
                    + $"{Shutdown.ProxySeconds} seconds after it. This value leaves the app none of its own, so v9 gives "
                    + "it the default. Set shutdown.timeoutSeconds to the time the app needs."
            ),
            V8SettingReason.InitialDelay => (
                false,
                "v9 holds the check off until the startup check passes, which gives the app 2 minutes by default. Set "
                    + $"health.startup in {AppPaths.Spec} so that it gives the app as long as it needs."
            ),
            V8SettingReason.Value => (false, $"Its value is not one that {AppPaths.Spec} takes for it."),
            _ => (false, "v9 decides this setting of the runtime, and does not apply the app's."),
        };
        var message =
            $"v9 does not apply {setting.Key} in {setting.File}. {instead} Then remove it from {setting.File}, which v9 ignores.";
        ValueList<Evidence> evidence = [new Evidence(setting.File, setting.Line, setting.Key)];
        return manual
            ? Finding.Manual("v9.deployment.notApplied", message, evidence)
            : Finding.Warning("v9.deployment.notApplied", message, evidence);
    }

    private static void RemoveCarriedOver(
        MigrationRun run,
        V8Deployment deployment,
        ValueList<OpenFile<YamlDocument>> values,
        ValueList<OpenFile<YamlDocument>> templates,
        List<RawEdit> chart
    )
    {
        var kept = 0;
        foreach (var file in values.Concat(templates))
        {
            if (!deployment.IsCarriedOver(file.Path))
            {
                kept++;
                continue;
            }

            run.Delete(file);
            run.Report(
                Finding.Changed(
                    "v9.deployment.removed",
                    $"Removed {file.Path}: v9 does what it asked for, with {AppPaths.Spec} where the app sets it.",
                    [new Evidence(file.Path)]
                )
            );
        }

        if (kept > 0 || values.Count + templates.Count == 0)
            return;

        foreach (var edit in chart)
        {
            foreach (var file in run.Open(edit))
            {
                run.Delete(file);
                run.Report(
                    Finding.Changed(
                        "v9.deployment.removed",
                        $"Removed {file.Path}: v9 deploys the app with the runtime's chart.",
                        [new Evidence(file.Path)]
                    )
                );
            }
        }
    }

    private sealed record Secrets(SecretAccess? Access, Finding Finding);

    // The secrets the code read before the upgrade, or null when it read none and there is nothing to say.
    private static Secrets? SecretsOf(ValueList<CSharpSource> files, bool mountsCredentials)
    {
        var names = new List<(string Name, Evidence At)>();
        var whole = new List<(string Why, Evidence At)>();
        foreach (var file in files)
        {
            var index = CSharpFileIndex.Of(file.Root);
            if (!index.HasAnyIdentifier([.. _byName, .. _whole]))
                continue;

            foreach (var node in file.Root.DescendantNodes())
            {
                switch (node)
                {
                    case InvocationExpressionSyntax call when Called(call) is { } name && _byName.Contains(name):
                        if (!IsSecretsClient(file.Semantics, call))
                            break;
                        var at = CSharpFile.At(file.Path, call, name);
                        if (SecretName(file.Semantics, call) is { } secret)
                            names.Add((secret, at));
                        else
                            whole.Add(($"{name} with a name that is not a constant", at));
                        break;
                    case InvocationExpressionSyntax call when Called(call) is { } name && _whole.Contains(name):
                        whole.Add((name, CSharpFile.At(file.Path, call, name)));
                        break;
                    case BaseObjectCreationExpressionSyntax create
                        when create is ObjectCreationExpressionSyntax { Type: var type }
                            && Simple(type) == "SecretClient":
                        whole.Add(("new SecretClient", CSharpFile.At(file.Path, create, "SecretClient")));
                        break;
                }
            }
        }

        if (whole.Count > 0)
        {
            var why = string.Join(", ", whole.Select(w => w.Why).Distinct(StringComparer.Ordinal));
            return new Secrets(
                SecretAccess.Everything,
                Finding.Warning(
                    "v9.deployment.secretsAll",
                    $"Set secrets.all in {AppPaths.Spec}, so that the app reads every secret in the service owner's vault: "
                        + $"the code reads secrets the upgrade cannot name ({why}). List the shared secrets it reads in "
                        + "secrets.names instead, when you know them.",
                    [.. whole.Select(w => w.At)]
                )
            );
        }

        if (names.Count > 0)
        {
            var listed = names.Select(n => n.Name).Distinct(StringComparer.Ordinal).ToList();
            return new Secrets(
                SecretAccess.Of(listed),
                Finding.Changed(
                    "v9.deployment.secretsNames",
                    $"Listed {string.Join(", ", listed)} in secrets.names in {AppPaths.Spec}: the code reads them "
                        + "from the service owner's vault.",
                    [.. names.Select(n => n.At)]
                )
            );
        }

        return mountsCredentials
            ? new Secrets(
                null,
                Finding.Info(
                    "v9.deployment.secretsNone",
                    "The app mounted the service owner's Key Vault credentials, but its code reads no secret from the "
                        + "vault that the upgrade can find. In v9 the app reads its own secrets, whose names start with "
                        + $"its name and --. List any shared secret it reads in secrets.names in {AppPaths.Spec}."
                )
            )
            : null;
    }

    // The name of the method a call calls, without what it is called on or its type arguments.
    private static string? Called(InvocationExpressionSyntax call) =>
        call.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            SimpleNameSyntax name => name.Identifier.ValueText,
            _ => null,
        };

    private static string? Simple(TypeSyntax type) =>
        type switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            SimpleNameSyntax name => name.Identifier.ValueText,
            _ => null,
        };

    // Whether the call may be to ISecretsClient. Without the compiler's word, a method of that name may be.
    private static bool IsSecretsClient(SemanticModel? semantics, InvocationExpressionSyntax call)
    {
        if (semantics?.GetSymbolInfo(call).Symbol is not IMethodSymbol method)
            return true;
        var type = method.ContainingType;
        return type.ToDisplayString() == SecretsClient
            || type.AllInterfaces.Any(i => i.ToDisplayString() == SecretsClient);
    }

    // The name of the secret, when it is a constant: a string, or a constant the compiler knows.
    private static string? SecretName(SemanticModel? semantics, InvocationExpressionSyntax call)
    {
        if (call.ArgumentList.Arguments is not [var argument, ..])
            return null;
        string? value = null;
        if (
            argument.Expression is LiteralExpressionSyntax literal
            && literal.IsKind(SyntaxKind.StringLiteralExpression)
        )
            value = literal.Token.ValueText;
        else if (semantics?.GetConstantValue(argument.Expression) is { HasValue: true, Value: string constant })
            value = constant;
        return value is not null && SecretAccess.IsName(value) ? value : null;
    }
}
