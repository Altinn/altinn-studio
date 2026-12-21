using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the settings v8 used to send the app's subscription key and platform access token with its calls to the
/// platform: <c>PlatformSettings:SubscriptionKey</c> and the <c>AccessTokenSettings</c> section. A v9 app calls the
/// platform through the platform proxy, which adds both. A <c>PlatformSettings</c> section that the removal leaves
/// with nothing in it goes too.
/// </summary>
internal sealed class PlatformCredentialSettings : IMigration
{
    private const string Why =
        "v9 apps send no subscription key or platform access token. The platform proxy adds the app's own to each call to the platform";

    // What the app template has always given the subscription key.
    private const string TemplatePlaceholder = "retrieved from environment at runtime";

    public string Id => "app.platformCredentialSettings";
    public string Name => "Subscription key and access token settings";
    public string CleanMessage => "No subscription key or access token settings";

    public void Define(MigrationBuilder migration)
    {
        var settings = migration.Edits(FormsAppFiles.AppSettings);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(settings))
            {
                var parser = new AppSettingsParser(file.Document);
                var writer = new AppSettingsWriter(file.Document, file.Edit);

                _ = parser.TryParse(V8Settings.SubscriptionKey, out var key, out _);
                var ownKey =
                    key is { Value: var text }
                    && !string.IsNullOrWhiteSpace(text)
                    && !text.Trim().Equals(TemplatePlaceholder, StringComparison.OrdinalIgnoreCase);
                if (writer.RemoveWithEmptiedSections([V8Settings.SubscriptionKey]))
                    run.Report(
                        Finding.Changed(
                            ownKey ? "settings.review" : "settings.removed",
                            $"Removed {V8Settings.SubscriptionKey.Key} from {file.Path}"
                                + (ownKey ? ", which gave it a value of its own: " : ": ")
                                + $"{Why}.",
                            [new Evidence(file.Path, key?.Range.Start.Line ?? 0, V8Settings.SubscriptionKey.Key)],
                            needsReview: ownKey
                        )
                    );

                var line = parser.TryFindSection(V8Settings.AccessTokenSettingsSection, out var section)
                    ? section.Range.Start.Line
                    : 0;
                if (writer.RemoveAll(V8Settings.AccessTokenSettingsSection))
                    run.Report(
                        Finding.Changed(
                            "settings.removed",
                            $"Removed the {V8Settings.AccessTokenSettingsSection} section from {file.Path}: {Why}.",
                            [new Evidence(file.Path, line, V8Settings.AccessTokenSettingsSection)]
                        )
                    );
            }
        });
    }
}
