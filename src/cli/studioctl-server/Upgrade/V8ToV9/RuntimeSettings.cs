using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the settings that v9 takes from the runtime, or from studioctl for a local run. The runtime's values
/// override the app's files, so a value in a file is never read and only goes stale. A file that gave one of them
/// another value than v8 gave the app is named, since the app may have depended on it. A section that the removal
/// leaves with nothing in it goes too. The keys of a feature that a local run does not have, as runtime version 9's
/// contract says, get findings of their own, which say so.
/// </summary>
internal sealed class RuntimeSettings : IMigration
{
    public string Id => "app.runtimeSettings";
    public string Name => "Settings the runtime supplies";
    public string CleanMessage => "No settings that the runtime supplies";

    // The keys that studioctl does not supply in a local run, with the feature each belongs to.
    private static readonly Lazy<IReadOnlyDictionary<string, string>> _notInLocalRun = new(NotInLocalRun);

    public void Define(MigrationBuilder migration)
    {
        var settings = migration.Edits(FormsAppFiles.AppSettings);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(settings))
            {
                var parser = new AppSettingsParser(file.Document);
                var writer = new AppSettingsWriter(file.Document, file.Edit);
                List<Evidence> v8 = [];
                List<Evidence> own = [];
                List<Evidence> kept = [];
                foreach (var setting in V8Settings.RuntimeSettings)
                {
                    var key = setting.Setting.Key;
                    // A text parses whatever it says.
                    _ = parser.TryParse(setting.Setting, out var value, out _);
                    if (parser.IsConfigured(setting.Setting))
                        (value is null || setting.IsV8Value(value.Value) ? v8 : own).Add(
                            new Evidence(file.Path, value?.Range.Start.Line ?? 0, key)
                        );
                    else if (HoldsMore(parser, key))
                        kept.Add(new Evidence(file.Path, Symbol: key));
                }

                writer.RemoveWithEmptiedSections(V8Settings.RuntimeSettings.Select(setting => setting.Setting));

                Report(
                    v8,
                    (keys, features, where) =>
                        Finding.Changed(
                            "runtimeSettings.removed",
                            $"Removed {keys} from {file.Path}: {Supplier(features)}.",
                            where
                        )
                );
                Report(
                    own,
                    (keys, features, where) =>
                        Finding.Changed(
                            "runtimeSettings.review",
                            $"Removed {keys} from {file.Path}, which gave them values of its own. The runtime's values replace them, so check that the app does not depend on them."
                                + (features is null ? "" : $" A local run does not have {features}."),
                            where,
                            needsReview: true
                        )
                );
                Report(
                    kept,
                    (keys, features, where) =>
                        Finding.Warning(
                            "runtimeSettings.remove",
                            $"Remove {keys} from {file.Path}: {Supplier(features)}, but they could not be removed automatically.",
                            where
                        )
                );
            }

            // One finding for the keys that a local run has, and one for those it does not, which names their
            // features. The findings and their keys follow the order of the file.
            void Report(List<Evidence> found, Func<string, string?, ValueList<Evidence>, Finding> finding)
            {
                foreach (
                    var local in found
                        .OrderBy(evidence => evidence.Line)
                        .GroupBy(evidence => _notInLocalRun.Value.ContainsKey(evidence.Symbol))
                )
                {
                    ValueList<Evidence> inFile = [.. local];
                    string? features = local.Key
                        ? string.Join(
                            " and ",
                            inFile
                                .Select(evidence => _notInLocalRun.Value[evidence.Symbol])
                                .Distinct(StringComparer.Ordinal)
                        )
                        : null;
                    run.Report(
                        finding(string.Join(", ", inFile.Select(evidence => evidence.Symbol)), features, inFile)
                    );
                }
            }
        });
    }

    private static string Supplier(string? featuresNotInLocalRun) =>
        featuresNotInLocalRun is null
            ? "the runtime supplies them, and studioctl for a local run"
            : $"the runtime supplies them where it supplies {featuresNotInLocalRun}, and a local run does not have {featuresNotInLocalRun}";

    private static IReadOnlyDictionary<string, string> NotInLocalRun()
    {
        var contract = AppContractResources.Read(typeof(RuntimeSettings).Assembly);
        // v9 runs on runtime version 9.
        var setup =
            RuntimeVersion.TryCreate(9, out var version) && contract.Find(version) is { } found
                ? found
                : throw new InvalidOperationException("The contract studioctl embeds has no runtime version 9.");
        return setup
            .RuntimeConfiguration.Concat(setup.FormsApp.RuntimeConfiguration)
            .Where(key => !key.LocalRun)
            .ToDictionary(
                key => key.Name,
                key =>
                    key.Required is KeyRequirement.ForFeature feature
                        ? feature.Feature
                        : throw new InvalidOperationException(
                            $"{key.Name} belongs to no feature, but a local run does not have it."
                        ),
                StringComparer.OrdinalIgnoreCase
            );
    }

    // An object or a list at the key, which can hold other settings and so is not the setting's to remove.
    private static bool HoldsMore(AppSettingsParser parser, string key)
    {
        var separator = key.LastIndexOf(':');
        return parser.TryFindSection(key[..separator], out var section) && section.HasKey(key[(separator + 1)..]);
    }
}
