using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

/// <summary>
/// Warns about keys in the <c>AppSettings</c> section of the app's <c>appsettings*.json</c> files that v9 no
/// longer reads: <c>AppBasePath</c> and the folder and file name settings. The app files are read from the content
/// root in the layout Studio creates, so the keys are inert; they are reported rather than deleted, since a value
/// other than the default is worth a look - it may mean the app's folders are laid out in a way v9 does not read.
/// </summary>
internal sealed class AppSettingsRemovedKeysDetector
{
    private const string SectionName = "AppSettings";

    private static readonly IReadOnlyDictionary<string, string> _defaults = new Dictionary<string, string>(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["AppBasePath"] = "",
        ["ConfigurationFolder"] = "config/",
        ["OptionsFolder"] = "options/",
        ["UiFolder"] = "ui/",
        ["ModelsFolder"] = "models/",
        ["TextFolder"] = "texts/",
        ["ProcessFolder"] = "process/",
        ["AuthorizationFolder"] = "authorization/",
        ["FormLayoutSettingsFileName"] = AppPaths.TaskSettingsFileName,
        ["FooterFileName"] = "footer.json",
        ["JsonSchemaFileName"] = "schema.json",
        ["ValidationConfigurationFileName"] = "validation.json",
        ["CalculationConfigurationFileName"] = "calculation.json",
        ["ApplicationMetadataFileName"] = AppPaths.MetadataFileName,
        ["ApplicationXACMLPolicyFileName"] = "policy.xml",
        ["ProcessFileName"] = "process.bpmn",
    };

    private const string Summary =
        "These AppSettings keys are no longer read in v9 and can be deleted: the app files are read from the "
        + "content root of the host in the folder layout Studio creates. A key with a value other than the default "
        + "is marked, since the app's files may then be somewhere v9 does not look. Keys found:";

    private readonly List<UpgradeMessage> _messages = [];
    private readonly List<UpgradeEvidence> _defaultsFound = [];
    private readonly List<UpgradeEvidence> _overridesFound = [];

    internal void Inspect(string file, AppSettingsDocument document)
    {
        if (document.Section(SectionName) is not { } section)
            return;

        foreach (var (key, property) in section)
        {
            if (!_defaults.TryGetValue(key, out var defaultValue))
                continue;

            if (_messages.Count == 0)
                _messages.Warn(Summary);
            var value = property?.GetValueKind() == JsonValueKind.String ? property.GetValue<string>() : null;
            var isDefault = string.Equals(
                (value ?? "").Trim('/', '\\'),
                defaultValue.Trim('/', '\\'),
                StringComparison.OrdinalIgnoreCase
            );
            var name = $"{SectionName}:{key}";
            _messages.Warn(
                isDefault
                    ? $"{file}: {name}"
                    : $"{file}: {name} = {property?.ToJsonString() ?? "null"} "
                        + $"(not the default '{defaultValue}' - check where the app's files are)"
            );
            var evidence = isDefault ? _defaultsFound : _overridesFound;
            evidence.Add(UpgradeEvidence.InApp(file, 0, name));
        }
    }

    internal SettingsStep Report()
    {
        var findings = new List<UpgradeFinding>();
        if (_defaultsFound.Count > 0)
            findings.Add(
                new UpgradeFinding(
                    "v9.settings.defaultPaths",
                    "Settings",
                    "deleteUnusedPaths",
                    "",
                    UpgradeSeverity.Info,
                    "Unused file and folder settings",
                    "v9 reads the files from the standard folders. You can delete these settings.",
                    _defaultsFound
                )
            );
        if (_overridesFound.Count > 0)
            findings.Add(
                new UpgradeFinding(
                    "v9.settings.customPaths",
                    "Settings",
                    "checkPaths",
                    "",
                    UpgradeSeverity.Review,
                    "Check the app's custom file and folder paths",
                    "v9 ignores these settings. Verify that the files are in the standard folders before deleting the overrides.",
                    _overridesFound
                )
            );
        var result = new MigrationResult(_messages, findings: findings);
        return new SettingsStep(
            "Removed AppSettings keys",
            result,
            "No removed AppSettings keys in the appsettings files"
        );
    }
}
