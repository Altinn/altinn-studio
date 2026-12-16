using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Says which data types of the app cannot be read, and which share an id. The migrations that go through the data
/// types leave out one they cannot parse without a word, because this check is where a person is told.
/// </summary>
internal sealed class DataTypes : IMigration
{
    public string Id => "app.dataTypes";
    public string Name => "Data types";
    public string CleanMessage => "Every data type can be read and has an id of its own";

    public void Define(MigrationBuilder migration)
    {
        var metadata = migration.ReadsSource(FormsAppFiles.Metadata);
        migration.Runs(run =>
        {
            if (run.Read(metadata) is not { } file)
                return;

            var v8 = new V8ApplicationMetadataParser(file.Document);
            var v9 = new V9ApplicationMetadataParser(file.Document);
            var ids = new List<(string Id, Evidence Where)>();
            foreach (var dataType in file.Document.DataTypes)
            {
                // Both versions read the id, so a data type without one is reported once.
                if (!v8.TryParse(dataType, out var read, out var problem))
                    run.Report(Finding.Unreadable(file.Path, problem));
                else
                    ids.Add((read.Id, new Evidence(file.Path, dataType.Range.Start.Line, read.Id)));

                if (!v9.TryParse(dataType, out _, out var inV9) && inV9 != problem)
                    run.Report(Finding.Unreadable(file.Path, inV9));
            }

            foreach (
                var shared in ids.GroupBy(dataType => dataType.Id, StringComparer.Ordinal).Where(g => g.Count() > 1)
            )
            {
                run.Report(
                    Finding.Warning(
                        "metadata.repeatedId",
                        $"{shared.Count()} data types in {file.Path} have the id '{shared.Key}', and what refers to that id means all of them. Give each data type an id of its own.",
                        [.. shared.Select(dataType => dataType.Where)]
                    )
                );
            }
        });
    }
}
