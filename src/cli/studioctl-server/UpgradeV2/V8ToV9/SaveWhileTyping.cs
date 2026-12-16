using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Makes every component a person types into save what is typed as it did. v8 reads whether it saves while it is
/// typed as true or false, and v9 reads only how long it waits before it saves. A component that saved while typing
/// waits as long as before. One that did not now waits long, which is the closest v9 comes, and a person is told how
/// to save less often.
/// </summary>
internal sealed class SaveWhileTyping : IMigration
{
    // Ten times the default wait of v9.
    private const int LongWait = 4000;

    public string Id => "layouts.saveWhileTyping";
    public string Name => "Saving while typing";
    public string CleanMessage => "Every component a person types into says how long it waits before it saves";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var v8 = new V8LayoutParser(page.Document);
                var writeV8 = new V8LayoutWriter(page.Edit);
                var writeV9 = new V9LayoutWriter(page.Edit);
                foreach (var component in page.Document.Components)
                {
                    if (
                        !v8.TryParse(component, out var read, out _)
                        || read is not V8TypingComponent { SaveWhileTyping: { } saves } typing
                    )
                        continue;

                    var evidence = new Evidence(page.Path, component.Range.Start.Line, typing.Id);
                    if (saves)
                    {
                        writeV8.RemoveSaveWhileTyping(component);
                        run.Report(
                            Finding.Changed(
                                "layouts.saveWhileTypingDefault",
                                $"Removed saveWhileTyping: true from '{typing.Id}' in {page.Path}. v9 saves while typing without it, after the same wait.",
                                [evidence]
                            )
                        );
                        continue;
                    }

                    writeV9.SetSaveWhileTyping(component, LongWait);
                    run.Report(
                        Finding.Warning(
                            "layouts.saveWhileTyping",
                            $"'{typing.Id}' in {page.Path} did not save while typing, which v9 cannot be told. It now waits "
                                + $"{LongWait} milliseconds before it saves, where the default is 400. To save less often, set "
                                + "autoSaveBehavior to onChangePage, for all tasks in App/ui/Settings.json or for one task under "
                                + "pages in App/ui/<task>/Settings.json.",
                            [evidence]
                        )
                    );
                }
            }
        });
    }
}
