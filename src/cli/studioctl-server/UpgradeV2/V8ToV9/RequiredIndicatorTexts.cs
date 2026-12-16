using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Removes the text an app gives <see cref="TextKeys.RequiredLabel"/>. In v8 it took the place of the asterisk beside
/// a required field, with a text such as "(må fylles ut)". v9 shows such a text itself, in a tag after the label, so
/// the app's text would only keep that from being translated and styled as the rest.
/// </summary>
internal sealed class RequiredIndicatorTexts : IMigration
{
    public string Id => "app.requiredIndicatorTexts";
    public string Name => "Required field marker texts";
    public string CleanMessage => $"No text for {TextKeys.RequiredLabel}";

    public void Define(MigrationBuilder migration)
    {
        var texts = migration.Edits(FormsAppFiles.TextResources);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(texts))
            {
                var parser = new FormsTextResourcesParser(file.Document);
                var writer = new FormsTextResourcesWriter(file.Edit);
                foreach (var resource in file.Document.Resources)
                {
                    if (!parser.TryParse(resource, out var text, out _) || text.Id != TextKeys.RequiredLabel)
                        continue;

                    writer.Remove(resource);
                    run.Report(
                        Finding.Changed(
                            "texts.requiredLabelRemoved",
                            $"Removed the text '{text.Value}' for '{TextKeys.RequiredLabel}' from {file.Path}. Required fields show the text v9 has for them, in a tag after the label.",
                            [new Evidence(file.Path, resource.Range.Start.Line, TextKeys.RequiredLabel)]
                        )
                    );
                }
            }
        });
    }
}
