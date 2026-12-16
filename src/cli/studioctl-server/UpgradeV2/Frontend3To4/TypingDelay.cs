using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class TypingDelay : IMigration
{
    private const int LongWait = 4000;

    public string Id => "layouts.typingDelay";
    public string Name => "Saving while typing";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            var disabled = new List<(string Name, Evidence Location)>();
            foreach (var page in run.Open(pages))
            {
                var parser = new Frontend3LayoutParser(page.Document);
                var v3 = new Frontend3LayoutWriter(page.Edit);
                var v4 = new V8LayoutWriter(page.Edit);

                foreach (var component in parser.Components.OfType<Frontend3TypingComponent>())
                {
                    var entry = component.Entry;
                    if (component.SaveWhileTyping is not { } enabled)
                        continue;
                    var evidence = LayoutComponents.At(page, component);
                    if (enabled)
                        v3.RemoveSaveWhileTyping(entry);
                    else
                    {
                        v4.SetSaveWhileTyping(entry, LongWait);
                        disabled.Add(($"{component.Type} '{component.Id}'", evidence));
                    }
                    var delay = enabled ? "the default delay" : $"{LongWait} milliseconds";
                    run.Report(
                        Finding.Changed(Id, $"Set '{component.Id}' to save while typing after {delay}.", [evidence])
                    );
                }
            }
            if (disabled.Count > 0)
                run.Report(
                    Finding.Warning(
                        "layouts.saveWhileTyping",
                        $"saveWhileTyping was false on {string.Join(", ", disabled.Select(item => item.Name))}."
                            + $" Frontend 4 now waits {LongWait} milliseconds before saving these fields instead of the default 400."
                            + " To save less often, set autoSaveBehavior to onChangePage under pages in Settings.json.",
                        [.. disabled.Select(item => item.Location)]
                    )
                );
        });
    }
}
