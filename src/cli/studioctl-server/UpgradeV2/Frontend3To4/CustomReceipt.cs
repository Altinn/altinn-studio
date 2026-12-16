using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.Frontend3To4;

internal sealed class CustomReceipt : IMigration
{
    public string Id => "layouts.customReceipt";
    public string Name => "Custom receipt";

    public void Define(MigrationBuilder migration)
    {
        var sets = migration.Edits(FormsAppFiles.LayoutSets);
        var settings = migration.Edits(FormsAppFiles.UiFolderSettings);
        var files = migration.Edits(FormsAppFiles.UiFolderFiles);
        migration.Runs(run =>
        {
            if (run.Open(sets) is not { } mapping)
            {
                run.Report(
                    Finding.Failed(
                        "layouts.receiptRequiresSets",
                        "Create layout-sets.json before upgrading the custom receipt."
                    )
                );
                return;
            }
            var folders = run.Open(files);
            if (folders.Any(file => file.Path.Value.StartsWith("App/ui/receipt/", StringComparison.Ordinal)))
                return;
            var declarations = new List<OpenFile<FormsUiSettingsDocument>>();
            string? source = null;
            string? folder = null;
            foreach (var file in run.Open(settings))
            {
                if (!Frontend3UiSettingsParser.TryParseReceipt(file.Document, out var name, out var problem))
                {
                    run.Report(
                        Finding.Warning(
                            "receipt.invalidName",
                            $"Expected a single receiptLayoutName string in {file.Path}.",
                            [new Evidence(file.Path, problem.Range.Start.Line)]
                        )
                    );
                    continue;
                }
                if (name is null)
                    continue;
                declarations.Add(file);
                if (source is not null)
                    run.Report(
                        Finding.Warning(
                            "receipt.additional",
                            $"Found another receiptLayoutName in {file.Path}. Using {source}.",
                            [new Evidence(file.Path)]
                        )
                    );
                else if (name.Length > 0)
                {
                    folder = file.Path.Directory[(AppPaths.Ui.Length + 1)..];
                    source = $"{file.Path.Directory}/layouts/{name}.json";
                }
            }
            if (source is null)
                return;
            var page = folders.FirstOrDefault(file => file.Path.Value == source);
            if (page is null)
            {
                run.Report(
                    Finding.Warning(
                        "receipt.missingPage",
                        $"Receipt layout {source} does not exist. Kept the receipt settings.",
                        [new Evidence(declarations[0].Path)]
                    )
                );
                return;
            }
            if (!mapping.Document.HasSets)
            {
                run.Report(
                    Finding.Warning(
                        "receipt.missingSets",
                        "layout-sets.json has no sets array.",
                        [new Evidence(mapping.Path)]
                    )
                );
                return;
            }
            var parser = new V8LayoutSetsParser(mapping.Document);
            string? dataType = null;
            foreach (var entry in mapping.Document.Sets)
            {
                if (parser.TryParse(entry, out var set, out _) && set.Id == folder && set.DataType is not null)
                {
                    dataType = set.DataType;
                    break;
                }
            }
            if (dataType is null)
            {
                run.Report(
                    Finding.Warning(
                        "receipt.missingDataType",
                        $"Could not find a data type for the custom receipt in layout set {folder}.",
                        [new Evidence(mapping.Path)]
                    )
                );
                return;
            }
            foreach (var file in declarations)
            {
                Frontend3UiSettingsWriter.RemoveReceiptLayoutName(file.Edit);
                run.Report(
                    Finding.Changed(
                        "receipt.removedName",
                        $"Removed receiptLayoutName from {file.Path}.",
                        [new Evidence(file.Path)]
                    )
                );
            }
            V8LayoutSetsWriter.AddSet(mapping.Edit, "receipt", dataType, "CustomReceipt");
            run.Report(
                Finding.Changed(
                    "receipt.created",
                    $"Added the receipt layout set for {dataType}.",
                    [new Evidence(mapping.Path)]
                )
            );
            var to = AppPath.Parse("App/ui/receipt/layouts/" + page.Path.FileName);
            run.Move(page, to);
            run.Report(
                Finding.Changed(
                    "receipt.moved",
                    $"Moved {source} to {to}.",
                    [new Evidence(page.Path), new Evidence(to)]
                )
            );
        });
    }
}
