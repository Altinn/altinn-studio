using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class MigrationGraphTests
{
    private static TestMigration Reads(string id, params AppFile<FormsApplicationMetadataDocument>[] files) =>
        new(
            id,
            migration =>
            {
                foreach (var file in files)
                    migration.Reads(file);
                migration.Runs(_ => { });
            }
        );

    private static int[] WaitsFor(MigrationGraph graph, int index) =>
        [.. graph.WaitsFor(index).Select(wait => wait.Migration)];

    [Fact]
    public void AMigrationWaitsForAnEarlierOneWhenEitherEditsAFileTheOtherUses()
    {
        var graph = MigrationGraph.Build([
            Names.Adds("edits", Names.A),
            Reads("reads", Names.A),
            Names.Adds("edits again", Names.A),
        ]);

        Assert.Empty(graph.WaitsFor(0));
        Assert.Equal([new Wait(0, Required: false, new FilePattern("a.json"))], graph.WaitsFor(1));
        Assert.Equal([0, 1], WaitsFor(graph, 2));
    }

    [Fact]
    public void AMigrationDependsOnAnEarlierOneThatEditsWhatItUsesAndNotOnOneThatOnlyReadIt()
    {
        var graph = MigrationGraph.Build([
            Names.Adds("edits", Names.A),
            Reads("reads", Names.A),
            Names.Adds("edits again", Names.A),
        ]);

        Assert.Equal(
            [new Wait(0, Required: false, new FilePattern("a.json")), new Wait(1, Required: false, null)],
            graph.WaitsFor(2)
        );
        Assert.Equal([true, false], graph.WaitsFor(2).Select(wait => wait.DependsOnIt));
    }

    [Fact]
    public void MigrationsThatShareNoEditedFileDoNotWait()
    {
        var graph = MigrationGraph.Build([
            Reads("reads", Names.A, Names.B),
            Reads("reads too", Names.A),
            Names.Adds("edits another", Names.C),
        ]);

        Assert.All(Enumerable.Range(0, 3), index => Assert.Empty(graph.WaitsFor(index)));
    }

    [Fact]
    public void ReadingTheAppBeforeTheUpgradeNeverWaits()
    {
        var fromSource = new TestMigration(
            "reads the source",
            migration =>
            {
                migration.ReadsSource(Names.A);
                migration.Runs(_ => { });
            }
        );

        var graph = MigrationGraph.Build([
            Names.Adds("edits", Names.A),
            fromSource,
            Names.Adds("edits again", Names.A),
        ]);

        Assert.Empty(graph.WaitsFor(1));
        Assert.Equal([0], WaitsFor(graph, 2));
    }

    [Fact]
    public void AMigrationWaitsForWhatItRequires()
    {
        var requires = new TestMigration(
            "requires",
            migration =>
            {
                migration.Requires("first");
                migration.Edits(Names.B);
                migration.Runs(_ => { });
            }
        );

        var graph = MigrationGraph.Build([Reads("first"), Names.Adds("edits", Names.B), requires]);

        Assert.Equal(
            [new Wait(0, Required: true, null), new Wait(1, Required: false, new FilePattern("b.json"))],
            graph.WaitsFor(2)
        );
    }

    [Fact]
    public void PathsThatDifferOnlyInCaseAreOneFile()
    {
        var graph = MigrationGraph.Build([Names.Adds("edits", Names.A), Reads("reads", Names.File("A.json"))]);

        Assert.Equal([0], WaitsFor(graph, 1));
    }

    [Fact]
    public void AnUpgradeThatCannotBeOrderedIsRefused()
    {
        var requiresLater = new TestMigration(
            "first",
            migration =>
            {
                migration.Requires("second");
                migration.Runs(_ => { });
            }
        );

        Assert.Contains(
            "requires 'second'",
            Assert
                .Throws<InvalidOperationException>(() => MigrationGraph.Build([requiresLater, Reads("second")]))
                .Message,
            StringComparison.Ordinal
        );
        Assert.Throws<InvalidOperationException>(() => MigrationGraph.Build([Reads("same"), Reads("same")]));
        Assert.Throws<InvalidOperationException>(() => MigrationGraph.Build([new TestMigration("nothing", _ => { })]));
    }
}
