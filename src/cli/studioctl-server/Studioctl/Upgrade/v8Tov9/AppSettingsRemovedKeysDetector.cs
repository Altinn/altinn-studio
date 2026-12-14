using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Warns about keys in the <c>AppSettings</c> section of the app's <c>appsettings*.json</c> files that v9 no
/// longer reads: <c>AppBasePath</c> and the folder and file name settings. The app files are read from the content
/// root in the layout Studio creates, so the keys are inert; they are reported rather than deleted, since a value
/// other than the default is worth a look - it may mean the app's folders are laid out in a way v9 does not read.
/// </summary>
internal sealed class AppSettingsRemovedKeysDetector
{
    private const string SectionName = "AppSettings";

    private const string ObsoletePathsSummary =
        "These AppSettings keys are no longer read in v9 and can be deleted: the app files are read from the "
        + "content root of the host in the folder layout Studio creates. A key with a value other than the default "
        + "is marked, since the app's files may then be somewhere v9 does not look. Keys found:";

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

    private readonly List<(string File, string Key, string Default, string? Override)> _settings = [];

    internal void Inspect(string file, AppSettingsDocument document)
    {
        if (document.Section(SectionName) is not { } section)
            return;

        foreach (var (key, property) in section)
        {
            if (!_defaults.TryGetValue(key, out var defaultValue))
                continue;

            var value = property?.GetValueKind() == JsonValueKind.String ? property.GetValue<string>() : null;
            var isDefault = string.Equals(
                (value ?? "").Trim('/', '\\'),
                defaultValue.Trim('/', '\\'),
                StringComparison.OrdinalIgnoreCase
            );
            _settings.Add(
                (file, $"{SectionName}:{key}", defaultValue, isDefault ? null : property?.ToJsonString() ?? "null")
            );
        }
    }

    internal IReadOnlyList<UpgradeFinding> Report()
    {
        var findings = new List<UpgradeFinding>();
        if (_settings.Count > 0)
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "settings.obsoletePaths",
                    ObsoletePathsSummary,
                    [.. _settings.Select(entry => UpgradeEvidence.InApp(entry.File, 0, entry.Key))]
                )
            );
            foreach (var setting in _settings)
            {
                var isCustom = setting.Override is not null;
                var message = isCustom
                    ? $"{setting.File}: {setting.Key} = {setting.Override} "
                        + $"(not the default '{setting.Default}' - check where the app's files are)"
                    : $"{setting.File}: {setting.Key}";
                findings.Add(
                    UpgradeFinding.Warning(
                        isCustom ? "settings.customPaths" : "settings.defaultPaths",
                        message,
                        [UpgradeEvidence.InApp(setting.File, 0, setting.Key)]
                    )
                );
            }
        }
        return findings;
    }
}
