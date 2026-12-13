using Altinn.Studio.Cli.Upgrade;
using Studioctl.Tests.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade;

public sealed class ChangeJournalTests
{
    [Fact]
    public void ComposesRevisionsIntoOneChangeAndDropsRevertedEdits()
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = Path.Join(workspace.Root, "App", "a");
        var temporary = file + ".tmp";
        var first = workspace.Journal.For("first");
        var second = workspace.Journal.For("second");
        first.Write(file, "one");
        first.Write(temporary, "transient");
        second.Write(file, "two");
        first.Write(file, "three");
        second.Delete(temporary);
        workspace.Journal.For("no-op").Write(file, "three");
        var candidate = workspace.InspectCandidate(CancellationToken.None);
        var change = Assert.Single(candidate.Changes);
        Assert.Equal("App/a", change.Path);
        Assert.Equal(["first", "second"], change.Owners);
        Assert.Equal("original", app.Read("a"));
        workspace.Apply(candidate, CancellationToken.None);
        Assert.Equal("three", app.Read("a"));
    }

    [Theory]
    [InlineData("created")]
    [InlineData("modified")]
    [InlineData("deleted")]
    [InlineData("after-rule")]
    public void RejectsUnattributedToolSideEffects(string operation)
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = Path.Join(workspace.Root, "App", "a");
        if (operation == "after-rule")
            workspace.Journal.For("rule").Write(file, "owned");
        if (operation == "deleted")
            File.Delete(file);
        else
            File.WriteAllText(operation == "created" ? file + ".new" : file, "unowned");
        Assert.Throws<InvalidDataException>(() => workspace.InspectCandidate(CancellationToken.None));
        Assert.Equal("original", app.Read("a"));
    }

    [Fact]
    public void AToolWriteCannotBeClaimedByTheNextRule()
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = Path.Join(workspace.Root, "App", "a");
        File.WriteAllText(file, "foreign");
        Assert.Throws<InvalidDataException>(() => workspace.Journal.For("next").Write(file, "claimed"));
        Assert.Equal("foreign", File.ReadAllText(file));
    }

    [Fact]
    public void PreflightsTheEntireBatchBeforeChangingTheFirstDocument()
    {
        using var app = new TempAppFolder();
        app.Write("a", "original");
        using var workspace = UpgradeWorkspace.Create(app.Root, CancellationToken.None);
        var file = Path.Join(workspace.Root, "App", "a");
        var create = new DocumentEdit(file + ".new", null, [1]);
        var stale = new DocumentEdit(file, [2], [3]);
        var outside = new DocumentEdit(Path.Join(app.Root, "new"), null, [4]);
        var writer = workspace.Journal.For("rule");
        Assert.Throws<InvalidDataException>(() => writer.Apply([create, stale]));
        Assert.Throws<InvalidDataException>(() => writer.Apply([create, outside]));
        Assert.Throws<InvalidDataException>(() => writer.Apply([create, create]));
        Assert.False(File.Exists(create.Path));
        Assert.False(File.Exists(outside.Path));
        Assert.Empty(workspace.InspectCandidate(CancellationToken.None).Changes);
    }

    [Fact]
    public void CanonicalizesExistingPathsAndRejectsCaseCollisionsOnCaseInsensitiveFilesystems()
    {
        using var app = new TempAppFolder();
        var original = "original"u8.ToArray();
        var actual = app.Write("config/ApplicationMetadata.json", "original");
        var source = UpgradeWorkspace.HashFiles(app.Root, TestContext.Current.CancellationToken);
        var journal = new ChangeJournal(app.Root, source, caseInsensitive: true);
        var lowercase = Path.Join(app.Root, "App", "config", "applicationmetadata.json");

        // Editing through a different casing updates the observed on-disk path cleanly.
        journal.For("rule").Apply([new DocumentEdit(lowercase, original, "updated"u8.ToArray())]);
        Assert.Equal("updated", File.ReadAllText(actual));
        var change = Assert.Single(
            journal.Verify(UpgradeWorkspace.HashFiles(app.Root, TestContext.Current.CancellationToken))
        );
        Assert.Equal("App/config/ApplicationMetadata.json", change.Path);

        // Creating a file whose path differs only in case from an existing entry is rejected.
        Assert.Throws<InvalidDataException>(() =>
            journal.For("collision").Apply([new DocumentEdit(lowercase, null, "clobber"u8.ToArray())])
        );
        Assert.Throws<InvalidDataException>(() =>
            journal
                .For("batch")
                .Apply([
                    new DocumentEdit(Path.Join(app.Root, "App", "new.txt"), null, [1]),
                    new DocumentEdit(Path.Join(app.Root, "App", "NEW.txt"), null, [2]),
                ])
        );
    }
}
