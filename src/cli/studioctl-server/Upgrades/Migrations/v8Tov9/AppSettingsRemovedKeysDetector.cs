using System.Text.Json;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record ObsoletePathSetting(int Order, string File, string Key, string Default, string? Override);

internal sealed record ObsoletePathSettings(ValueList<ObsoletePathSetting> Settings) : UpgradeDetail;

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

    private readonly List<ObsoletePathSetting> _settings = [];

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
                new ObsoletePathSetting(
                    _settings.Count,
                    file,
                    $"{SectionName}:{key}",
                    defaultValue,
                    isDefault ? null : property?.ToJsonString() ?? "null"
                )
            );
        }
    }

    internal UpgradeStep Report()
    {
        var findings = new List<UpgradeFinding>();
        foreach (var group in _settings.GroupBy(entry => entry.Override is not null).OrderBy(group => group.Key))
        {
            var custom = group.Key;
            findings.Add(
                UpgradeFinding.Decision(
                    custom ? "v9.settings.customPaths" : "v9.settings.defaultPaths",
                    "Settings",
                    custom ? "checkPaths" : "deleteUnusedPaths",
                    custom ? UpgradeSeverity.Review : UpgradeSeverity.Info,
                    UpgradeDisposition.Advisory,
                    [.. group.Select(entry => UpgradeEvidence.InApp(entry.File, 0, entry.Key))]
                ) with
                {
                    Detail = new ObsoletePathSettings([.. group]),
                }
            );
        }
        return UpgradeStep.Part("settings.paths", findings);
    }
}
