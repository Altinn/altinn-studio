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

    private sealed record SettingsFile(string Path, byte[] Content);

    private readonly List<SettingsFile> _files;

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

    private AppSettingsEFormidlingRewriter(List<SettingsFile> files) => _files = files;

    /// <summary>
    /// Interpret and retire the gate from the same revision. If a setting changes while the
    /// service task is being planned, its edit must fail verification instead of losing the change.
    /// </summary>
    public static async Task<AppSettingsEFormidlingRewriter> Read(string appFolder, bool cleanupOnly = false)
    {
        var files = new List<SettingsFile>();
        if (!Directory.Exists(appFolder))
            return new(files);

        foreach (var file in Directory.EnumerateFiles(appFolder, AppPaths.AppSettingsFilePattern))
        {
            try
            {
                var content = await File.ReadAllBytesAsync(file);
                if (!cleanupOnly || MentionsGate(content))
                    files.Add(new SettingsFile(file, content));
            }
            catch (Exception ex) when (cleanupOnly && ex is IOException or UnauthorizedAccessException)
            {
                // App settings already reports unreadable files. A check for leftover gates
                // must not block an app that has no legacy shipment configuration.
            }
        }
        return new(files);
    }

    private static bool MentionsGate(byte[] source) =>
        AppFileText.TryDecode(source, out var text, out _)
        && text.Contains("EnableEFormidling", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Computes the effective enablement per hosting environment: an environment-specific
    /// appsettings file wins over the base appsettings.json; an unset flag means disabled (the
    /// legacy backend defaulted to not sending).
    /// </summary>
    public EFormidlingGate ReadGate()
    {
        var baseFile = _files.Find(file =>
            Path.GetFileName(file.Path).Equals(AppPaths.AppSettingsFileName, StringComparison.OrdinalIgnoreCase)
        );
        var baseValue = baseFile is not null && ReadFlag(baseFile.Path, baseFile.Content) == true;
        var overrides = new Dictionary<string, (bool Enabled, string File)>(StringComparer.Ordinal);

        foreach (var (file, source) in _files)
        {
            var environmentName = GetEnvironmentName(file);
            if (environmentName is null)
                continue; // The base appsettings.json, already handled.

            var value = ReadFlag(file, source);
            if (value is null)
                continue;

            if (!_environmentBuckets.TryGetValue(environmentName, out var bucket))
            {
                if (value != baseValue)
                {
                    var fileName = Path.GetFileName(file);
                    _findings.Add(
                        UpgradeFinding.Warning(
                            "eformidling.unmappedEnvironment",
                            $"{fileName} sets AppSettings:EnableEFormidling to {value.Value} but the "
                                + $"'{environmentName}' environment does not map to a known Altinn hosting environment. "
                                + "The value was ignored - adjust <altinn:disabled> on the eFormidling service task "
                                + "manually if needed.",
                            [GateEvidence(file)]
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
                        [GateEvidence(existing.File), GateEvidence(file)]
                    )
                );
                if (!existing.Enabled)
                    overrides[bucket] = (true, file);
                continue;
            }

            overrides[bucket] = (value.Value, file);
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
        foreach (var (file, source) in _files)
        {
            if (!MentionsGate(source))
                continue;

            // Locate and verify the nested setting with the same editor as the other settings
            // rules. A comment, a string value or a switch under a different section is unrelated.
            var edit = AppSettingsDocument.Read(source)?.Remove(_gateKeys, allowTrailingComment: false);
            if (edit?.Decisions is not [var gate])
                continue;

            var fileName = Path.GetFileName(file);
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
                        [GateEvidence(file, gate.Line)]
                    )
                );
                continue;
            }

            void ReportInvalidGateRewrite(string reason) =>
                _findings.Add(
                    UpgradeFinding.Warning(
                        "eformidling.invalidGateRewrite",
                        $"Removing EnableEFormidling from {fileName} would produce invalid JSON "
                            + $"({reason}). Left the file unchanged - the setting has no effect in v9 and can be "
                            + "removed manually.",
                        [GateEvidence(file, gate.Line)]
                    )
                );

            if (!AppFileText.TryDecode(edit.Replacement, out var replacementText, out _))
            {
                ReportInvalidGateRewrite("invalid UTF-8");
                continue;
            }

            try
            {
                using var _ = JsonDocument.Parse(replacementText, AppJsonOptions.Document);
            }
            catch (JsonException ex)
            {
                ReportInvalidGateRewrite(ex.Message);
                continue;
            }

            if (retire)
                edits.Add(WorkspaceEdit.Replace(file, source, edit.Replacement));
        }
        return edits;
    }

    private static UpgradeEvidence GateEvidence(string file, int line = 0) =>
        UpgradeEvidence.InApp(Path.GetFileName(file), line, GateKey);

    /// <summary>Returns the environment part of appsettings.{Environment}.json, or null for appsettings.json.</summary>
    private static string? GetEnvironmentName(string file)
    {
        var name = Path.GetFileName(file);
        const string prefix = "appsettings.";
        const string suffix = ".json";
        if (name.Length <= prefix.Length + suffix.Length)
            return null;

        return name[prefix.Length..^suffix.Length];
    }

    private bool? ReadFlag(string file, byte[] source)
    {
        try
        {
            using var stream = new MemoryStream(source, writable: false);
            using var reader = new StreamReader(stream);
            using var doc = JsonDocument.Parse(reader.ReadToEnd(), AppJsonOptions.Document);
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
                _ => WarnUnparsableFlag(file, flag),
            };
        }
        catch (JsonException ex)
        {
            _findings.Add(
                UpgradeFinding.Warning(
                    "eformidling.unreadableAppSettings",
                    $"Could not parse {Path.GetFileName(file)} ({ex.Message}); ignored it.",
                    [GateEvidence(file)]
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

    private bool? WarnUnparsableFlag(string file, JsonElement flag)
    {
        _findings.Add(
            UpgradeFinding.Warning(
                "eformidling.invalidGate",
                $"AppSettings:EnableEFormidling in {Path.GetFileName(file)} has an unexpected value "
                    + $"({flag.GetRawText()}); treated it as unset.",
                [GateEvidence(file)]
            )
        );
        return null;
    }
}
