using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Moves the texts an app gives built-in keys to the keys v9 looks them up by. Left under the v8 key, such a text
/// would no longer be found, and the app would show the built-in text in its place. A language that has a text under
/// both keys is left to a person. A text resource that cannot be parsed is left as it is, and
/// <see cref="TextResources"/> reports it.
/// </summary>
internal sealed class TextResourceKeys : IMigration
{
    public string Id => "app.textResourceKeys";
    public string Name => "Renamed text keys";
    public string CleanMessage => "No texts for the renamed text keys";

    public void Define(MigrationBuilder migration)
    {
        var texts = migration.Edits(FormsAppFiles.TextResources);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(texts))
            {
                var parser = new FormsTextResourcesParser(file.Document);
                var writer = new FormsTextResourcesWriter(file.Edit);
                var renamed = new List<string>();
                var where = new List<Evidence>();
                foreach (var (v8, v9) in TextKeys.Renamed)
                {
                    var underV8 = parser.WithId(v8);
                    if (underV8.Count == 0)
                        continue;

                    if (parser.WithId(v9) is { Count: > 0 } underV9)
                    {
                        run.Report(
                            Finding.Manual(
                                "texts.conflict",
                                $"{file.Path} has texts for both '{v8}' and '{v9}'. v9 uses only '{v9}'. Remove '{v8}' when you have checked its text.",
                                [.. underV8.Concat(underV9).Select(resource => At(file.Path, resource, v8))]
                            )
                        );
                        continue;
                    }

                    foreach (var resource in underV8)
                    {
                        writer.SetId(resource, v9);
                        where.Add(At(file.Path, resource, v8));
                    }
                    renamed.Add($"'{v8}' to '{v9}'");
                }

                if (renamed.Count > 0)
                    run.Report(
                        Finding.Changed(
                            "texts.renamed",
                            $"Renamed the text key {string.Join(", ", renamed)} in {file.Path}.",
                            [.. where]
                        )
                    );
            }
        });
    }

    private static Evidence At(AppPath path, TextResourceEntry resource, string key) =>
        new(path, resource.Range.Start.Line, key);
}
