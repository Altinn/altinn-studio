using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Makes every date picker of the layout pages store and show dates as it did. v8 stores the time with the date unless
/// told not to, and v9 stores only the date. v8 reads a format written with the tokens of Moment.js, and v9 reads only
/// those of Unicode, so a format in those of Moment.js gets the same format in those of Unicode.
/// </summary>
internal sealed class Datepickers : IMigration
{
    // The formats that apps write with the tokens of Moment.js, and the same formats in those of Unicode.
    private static readonly Dictionary<string, string> _unicodeFormats = new(StringComparer.Ordinal)
    {
        ["DD.MM.YYYY"] = "dd.MM.yyyy",
        ["DD/MM/YYYY"] = "dd/MM/yyyy",
        ["YYYY-MM-DD"] = "yyyy-MM-dd",
    };

    public string Id => "layouts.datepickers";
    public string Name => "Date pickers";
    public string CleanMessage => "Every date picker stores and shows dates as it did";

    public void Define(MigrationBuilder migration)
    {
        var pages = migration.Edits(FormsAppFiles.Layouts);
        migration.Runs(run =>
        {
            foreach (var page in run.Open(pages))
            {
                var v8 = new V8LayoutParser(page.Document);
                var v9 = new V9LayoutWriter(page.Edit);
                foreach (var component in page.Document.Components)
                {
                    if (!v8.TryParse(component, out var read, out _) || read is not V8Datepicker datepicker)
                        continue;

                    var evidence = new Evidence(page.Path, component.Range.Start.Line, datepicker.Id);
                    if (datepicker.TimeStamp is null)
                    {
                        v9.SetTimeStamp(component, true);
                        run.Report(
                            Finding.Changed(
                                "layouts.datepickerTimeStamp",
                                $"Made the date picker '{datepicker.Id}' in {page.Path} store the time with the date, as it did.",
                                [evidence]
                            )
                        );
                    }

                    if (datepicker.Format is { } format && _unicodeFormats.TryGetValue(format, out var unicode))
                    {
                        v9.SetFormat(component, unicode);
                        run.Report(
                            Finding.Changed(
                                "layouts.datepickerFormat",
                                $"Changed the format of the date picker '{datepicker.Id}' in {page.Path} from {format} to {unicode}, which says the same.",
                                [evidence]
                            )
                        );
                    }
                }
            }
        });
    }
}
