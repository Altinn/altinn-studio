using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.Frontend3To4;

internal sealed class TypingDelay : IMigration
{
    public string Id => "layouts.typingDelay";
    public string Name => "Saving while typing";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.LayoutSetPages);
        migration.Runs(run =>
        {
            var disabled = new List<(string Name, Evidence Location)>();
            foreach (
                var (component, evidence, _, v3, v4) in LayoutPages.Frontend3<Frontend3TypingComponent>(run.Open(pages))
            )
            {
                var entry = component.Entry;
                if (component.SaveWhileTyping is not { } enabled)
                    continue;

                if (enabled)
                    v3.RemoveSaveWhileTyping(entry);
                else
                {
                    v4.SetSaveWhileTyping(entry, LayoutPages.LongWait);
                    disabled.Add(($"{component.Type} '{component.Id}'", evidence));
                }
                var delay = enabled ? "the default delay" : $"{LayoutPages.LongWait} milliseconds";
                run.Report(
                    Finding.Changed(Id, $"Set '{component.Id}' to save while typing after {delay}.", [evidence])
                );
            }
            if (disabled.Count > 0)
                run.Report(
                    Finding.Warning(
                        "layouts.saveWhileTyping",
                        $"saveWhileTyping was false on {string.Join(", ", disabled.Select(item => item.Name))}."
                            + $" Frontend 4 now waits {LayoutPages.LongWait} milliseconds before saving these fields instead of the default 400."
                            + " To save less often, set autoSaveBehavior to onChangePage under pages in Settings.json.",
                        [.. disabled.Select(item => item.Location)]
                    )
                );
        });
    }
}
