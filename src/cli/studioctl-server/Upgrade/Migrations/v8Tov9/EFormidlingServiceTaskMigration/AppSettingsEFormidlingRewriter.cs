using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.EFormidlingServiceTaskMigration;

/// <summary>
/// Effective legacy eFormidling enablement per hosting environment, computed from the
/// <c>AppSettings:EnableEFormidling</c> flag across appsettings files. The v9 BPMN configuration
/// expresses the same gate with <c>&lt;altinn:disabled env="..."&gt;</c> elements.
/// </summary>
internal sealed record EFormidlingGate(bool Development, bool Staging, bool Production)
{
    public bool EnabledAnywhere => Development || Staging || Production;

    public bool EnabledEverywhere => Development && Staging && Production;

    /// <summary>Hosting environment names (BPMN 'env' attribute values) where eFormidling was off.</summary>
    public IReadOnlyList<string> DisabledEnvironments()
    {
        var disabled = new List<string>(3);
        if (!Development)
            disabled.Add("development");
        if (!Staging)
            disabled.Add("staging");
        if (!Production)
            disabled.Add("production");
        return disabled;
    }
}

/// <summary>
/// Reads the deprecated <c>AppSettings:EnableEFormidling</c> flag from the app's appsettings files
/// and strips it once the gate has been migrated to the BPMN service task configuration. In the
/// legacy backend the flag decided whether the eFormidling shipment was sent at all; the setting no
/// longer exists in v9.
/// </summary>
internal sealed class AppSettingsEFormidlingRewriter
{
    private const string GateKey = "AppSettings:EnableEFormidling";

    private readonly List<AppFile> _files;

    private static readonly HashSet<string> _gateKeys = new(StringComparer.OrdinalIgnoreCase) { GateKey };

    // Do not publish settings diagnostics if installing the task was blocked.
    private readonly List<UpgradeFinding> _findings = [];
    public IReadOnlyList<UpgradeFinding> Findings => _findings;

    // ASPNETCORE_ENVIRONMENT names as they map onto the Altinn hosting environments used by the
    // BPMN 'env' attribute. Keep in sync with AltinnEnvironments in Altinn.App.Core.
    private static readonly Dictionary<string, string> _environmentBuckets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["development"] = "development",
        ["dev"] = "development",
        ["local"] = "development",
        ["localtest"] = "development",
        ["staging"] = "staging",
        ["test"] = "staging",
        ["at22"] = "staging",
        ["at23"] = "staging",
        ["at24"] = "staging",
        ["tt02"] = "staging",
        ["yt01"] = "staging",
        ["production"] = "production",
        ["prod"] = "production",
        ["produksjon"] = "production",
    };

    private AppSettingsEFormidlingRewriter(List<AppFile> files) => _files = files;

    /// <summary>
    /// Interpret and retire the gate from the same revision. If a setting changes while the
    /// service task is being planned, its edit must fail verification instead of losing the change.
    /// </summary>
    public static async Task<AppSettingsEFormidlingRewriter> Read(
        UpgradeApp app,
        bool cleanupOnly = false,
        CancellationToken token = default
    )
    {
        var files = new List<AppFile>();
        foreach (
            var path in app.EnumerateFiles(app.ProjectDirectory, AppPaths.AppSettingsFilePattern, recursive: false)
        )
        {
            try
            {
                if (await app.Read(path, token) is not { } file)
                    continue;
                if (!cleanupOnly || MentionsGate(file))
                    files.Add(file);
            }
            catch (Exception ex) when (cleanupOnly && ex is IOException or UnauthorizedAccessException)
            {
                // App settings already reports unreadable files. A check for leftover gates
                // must not block an app that has no legacy shipment configuration.
            }
        }
        return new(files);
    }

    private static bool MentionsGate(AppFile file) =>
        file.TryAsText(out var doc) && doc.Text.Contains("EnableEFormidling", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Computes the effective enablement per hosting environment: an environment-specific
    /// appsettings file wins over the base appsettings.json; an unset flag means disabled (the
    /// legacy backend defaulted to not sending).
    /// </summary>
    public EFormidlingGate ReadGate()
    {
        var baseFile = _files.Find(file =>
            file.Path.FileName.Equals(AppPaths.AppSettingsFileName, StringComparison.OrdinalIgnoreCase)
        );
        var baseValue = baseFile is not null && ReadFlag(baseFile) == true;
        var overrides = new Dictionary<string, (bool Enabled, AppPath File)>(StringComparer.Ordinal);

        foreach (var file in _files)
        {
            var environmentName = GetEnvironmentName(file.Path);
            if (environmentName is null)
                continue; // The base appsettings.json, already handled.

            var value = ReadFlag(file);
            if (value is null)
                continue;

            if (!_environmentBuckets.TryGetValue(environmentName, out var bucket))
            {
                if (value != baseValue)
                {
                    var fileName = file.Path.FileName;
                    _findings.Add(
                        UpgradeFinding.Warning(
                            "eformidling.unmappedEnvironment",
                            $"{fileName} sets AppSettings:EnableEFormidling to {value.Value} but the "
                                + $"'{environmentName}' environment does not map to a known Altinn hosting environment. "
                                + "The value was ignored - adjust <altinn:disabled> on the eFormidling service task "
                                + "manually if needed.",
                            [GateEvidence(file.Path)]
                        )
                    );
                }
                continue;
            }

            if (overrides.TryGetValue(bucket, out var existing) && existing.Enabled != value)
            {
                _findings.Add(
                    UpgradeFinding.Warning(
                        "eformidling.conflictingEnvironment",
                        $"Multiple appsettings files disagree about AppSettings:EnableEFormidling for the "
                            + $"'{bucket}' hosting environment. Treated it as enabled - adjust <altinn:disabled> on "
                            + "the eFormidling service task manually if needed.",
                        [GateEvidence(existing.File), GateEvidence(file.Path)]
                    )
                );
                if (!existing.Enabled)
                    overrides[bucket] = (true, file.Path);
                continue;
            }

            overrides[bucket] = (value.Value, file.Path);
        }

        bool Enabled(string environment) =>
            overrides.TryGetValue(environment, out var setting) ? setting.Enabled : baseValue;
        return new EFormidlingGate(Enabled("development"), Enabled("staging"), Enabled("production"));
    }

    /// <summary>
    /// Only retire a whole-line switch after its metadata was successfully removed. Look for the
    /// same blocked edits on a retry, without changing settings in apps that had no legacy block.
    /// </summary>
    public IReadOnlyList<WorkspaceEdit> PlanGateCleanup(bool retire)
    {
        var edits = new List<WorkspaceEdit>();
        foreach (var file in _files)
        {
            if (!MentionsGate(file))
                continue;

            // Locate and verify the nested setting with the same editor as the other settings
            // rules. A comment, a string value or a switch under a different section is unrelated.
            var edit = AppSettingsDocument.Read(file.Bytes.ToArray())?.Remove(_gateKeys, allowTrailingComment: false);
            if (edit?.Decisions is not [var gate])
                continue;

            var fileName = file.Path.FileName;
            // The gate editor accepts only literal true and false, optionally quoted. An unusual
            // value needs review even if the JSON editor could safely remove its entire line.
            if (edit.Replacement is null || gate.Flag?.Literal.Trim('"') is not ("true" or "false"))
            {
                _findings.Add(
                    UpgradeFinding.Warning(
                        "eformidling.retainedGate",
                        $"Found EnableEFormidling on a line with unexpected formatting in "
                            + $"{fileName} (line {gate.Line}); left it in place - the setting has no "
                            + "effect in v9 and can be removed manually.",
                        [GateEvidence(file.Path, gate.Line)]
                    )
                );
                continue;
            }

            if (retire)
                edits.Add(file.Replace(edit.Replacement));
        }
        return edits;
    }

    private static UpgradeEvidence GateEvidence(AppPath file, int line = 0) =>
        UpgradeEvidence.InApp(file.FileName, line, GateKey);

    /// <summary>Returns the environment part of appsettings.{Environment}.json, or null for appsettings.json.</summary>
    private static string? GetEnvironmentName(AppPath file)
    {
        var name = file.FileName;
        const string prefix = "appsettings.";
        const string suffix = ".json";
        if (name.Length <= prefix.Length + suffix.Length)
            return null;

        return name[prefix.Length..^suffix.Length];
    }

    private bool? ReadFlag(AppFile file)
    {
        if (!file.TryAsText(out var textDoc))
        {
            _findings.Add(
                UpgradeFinding.Warning(
                    "eformidling.unreadableAppSettings",
                    $"Could not parse {file.Path.FileName} (invalid UTF-8); ignored it.",
                    [GateEvidence(file.Path)]
                )
            );
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(textDoc.Text, AppJsonOptions.Document);
            if (
                doc.RootElement.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(doc.RootElement, "AppSettings", out var appSettings)
                || appSettings.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(appSettings, "EnableEFormidling", out var flag)
            )
            {
                return null;
            }

            return flag.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                // The configuration binder also accepts string values.
                JsonValueKind.String when bool.TryParse(flag.GetString(), out var parsed) => parsed,
                _ => WarnUnparsableFlag(file.Path, flag),
            };
        }
        catch (JsonException ex)
        {
            _findings.Add(
                UpgradeFinding.Warning(
                    "eformidling.unreadableAppSettings",
                    $"Could not parse {file.Path.FileName} ({ex.Message}); ignored it.",
                    [GateEvidence(file.Path)]
                )
            );
            return null;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private bool? WarnUnparsableFlag(AppPath file, JsonElement flag)
    {
        _findings.Add(
            UpgradeFinding.Warning(
                "eformidling.invalidGate",
                $"AppSettings:EnableEFormidling in {file.FileName} has an unexpected value "
                    + $"({flag.GetRawText()}); treated it as unset.",
                [GateEvidence(file)]
            )
        );
        return null;
    }
}
