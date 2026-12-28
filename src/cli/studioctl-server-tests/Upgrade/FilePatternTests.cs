using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class FilePatternTests
{
    [Theory]
    [InlineData("App/config/texts/resource.*.json", "App/config/texts/resource.nb.json", true)]
    [InlineData("App/config/texts/resource.*.json", "App/config/texts/resource.json", false)]
    [InlineData("App/config/texts/resource.*.json", "App/config/texts/old/resource.nb.json", false)]
    [InlineData("App/config/texts/resource.*.json", "app/config/texts/resource.nb.json", false)]
    [InlineData("App/ui/*/Settings.json", "App/ui/Task_1/Settings.json", true)]
    [InlineData("App/ui/*/Settings.json", "App/ui/Settings.json", false)]
    [InlineData("App/ui/**", "App/ui/Task_1/layouts/Page.json", true)]
    [InlineData("App/ui/**", "App/ui", true)]
    [InlineData("App/ui/**", "App/ui2/Page.json", false)]
    [InlineData("App/**/*.json", "App/appsettings.json", true)]
    [InlineData("App/**/*.json", "App/config/texts/resource.nb.json", true)]
    [InlineData("App/**/*.json", "App/Program.cs", false)]
    [InlineData("**/*.cs", "Program.cs", true)]
    [InlineData("**/*.cs", "App/Program.cs", true)]
    [InlineData("**/*.cs", "App/a/b/Program.cs", true)]
    [InlineData("**/*.cs", "App/Program.csproj", false)]
    [InlineData("**", "a.json", true)]
    [InlineData("**", "a/b/c.json", true)]
    [InlineData("**/a/**/b", "a/b", true)]
    [InlineData("**/a/**/b", "x/a/b", true)]
    [InlineData("**/a/**/b", "a/y/b", true)]
    [InlineData("**/a/**/b", "x/y/a/z/w/b", true)]
    [InlineData("**/a/**/b", "x/b/a", false)]
    [InlineData("**/a/**/b", "x/a/y/c", false)]
    [InlineData("App/**/**/a.json", "App/a.json", true)]
    [InlineData("App/**/**/a.json", "App/x/y/a.json", true)]
    [InlineData("App/a?.json", "App/ab.json", true)]
    [InlineData("App/a?.json", "App/abc.json", false)]
    [InlineData("App/a?.json", "App/a.json", false)]
    [InlineData("App/a/b", "App/a", false)]
    [InlineData("App/a", "App/a/b", false)]
    [InlineData("a.json", "a.json", true)]
    [InlineData("a.json", "A.json", false)]
    public void APatternMatchesThePathsItStandsFor(string pattern, string path, bool matches)
    {
        Assert.Equal(matches, new FilePattern(pattern).Matches(AppPath.Parse(path), ignoreCase: false));
    }

    [Theory]
    [InlineData("App/config/texts/resource.*.json", "app/Config/texts/Resource.NB.json", true)]
    [InlineData("App/App.csproj", "app/app.csproj", true)]
    [InlineData("App/**/*.JSON", "app/a/b/page.json", true)]
    [InlineData("App/a?.json", "APP/AB.JSON", true)]
    [InlineData("App/App.csproj", "app/other.csproj", false)]
    public void WhereTheFileSystemIgnoresCaseSoDoesAPattern(string pattern, string path, bool matches)
    {
        Assert.Equal(matches, new FilePattern(pattern).Matches(AppPath.Parse(path), ignoreCase: true));
    }

    [Theory]
    [InlineData("App/App.csproj", true)]
    [InlineData("App/config/texts/resource.*.json", false)]
    [InlineData("App/a?.json", false)]
    [InlineData("App/**", false)]
    public void IsLiteralReflectsWhetherThePatternHasWildcards(string pattern, bool expected)
    {
        Assert.Equal(expected, new FilePattern(pattern).IsLiteral);
    }

    [Theory]
    [InlineData("a.json", "a.json", true)]
    [InlineData("a.json", "A.json", true)]
    [InlineData("a.json", "b.json", false)]
    [InlineData("App/config/texts/resource.*.json", "App/config/texts/resource.nb.json", true)]
    [InlineData("App/config/texts/resource.*.json", "App/config/applicationmetadata.json", false)]
    [InlineData("App/config/texts/resource.*.json", "App/config/texts/*.nb.json", true)]
    [InlineData("App/**/*.json", "App/config/applicationmetadata.json", true)]
    [InlineData("App/**/*.json", "Dockerfile", false)]
    [InlineData("App/ui/*/Settings.json", "App/ui/Settings.json", false)]
    [InlineData("App/ui/**", "App/models/model.cs", false)]
    [InlineData("App/**/a.json", "App/x/y/a.json", true)]
    [InlineData("App/**/a.json", "App/a.json", true)]
    [InlineData("App/**/a.json", "App/x/y/b.json", false)]
    [InlineData("App/*.nb.json", "App/*.en.json", false)]
    [InlineData("App/a*.json", "App/*b.json", true)]
    [InlineData("App/a?.json", "App/ab.json", true)]
    [InlineData("App/a?.json", "App/abc.json", false)]
    [InlineData("**/*.csproj", "App/App.csproj", true)]
    [InlineData("**/*.csproj", "App/**/*.cs", false)]
    [InlineData("**/*.csproj", "App/ui/**/layouts/*.json", false)]
    [InlineData("**/*.cs", "App/**/*.cs", true)]
    [InlineData("**/appsettings*.json", "App/appsettings.Production.json", true)]
    [InlineData("**/appsettings*.json", "App/config/applicationmetadata.json", false)]
    [InlineData("**/Settings.json", "App/ui/**", true)]
    [InlineData("App/**", "App", true)]
    [InlineData("App/**/x", "App", false)]
    [InlineData("**", "anything/at/all.txt", true)]
    [InlineData("**/a/**/b", "**/b/**/a", false)]
    [InlineData("**/a/**", "**/b/**", true)]
    [InlineData("a/**/b", "a/c", false)]
    public void TwoPatternsOverlapWhenOnePathCanMatchBoth(string left, string right, bool overlap)
    {
        Assert.Equal(overlap, new FilePattern(left).Overlaps(new FilePattern(right)));
        Assert.Equal(overlap, new FilePattern(right).Overlaps(new FilePattern(left)));
    }

    private static readonly AppFileSet<FormsApplicationMetadataDocument> _lists = new(
        "lists/*.json",
        FormsApplicationMetadataDocument.TryParse
    );

    private static TestMigration AddsToEach(string id, List<string>? seen = null) =>
        new(
            id,
            migration =>
            {
                var lists = migration.Edits(_lists);
                migration.Runs(run =>
                {
                    foreach (var file in run.Open(lists))
                    {
                        seen?.Add(file.Path.Value);
                        Names.Add(file, id);
                    }
                });
            }
        );

    [Fact]
    public async Task AMigrationGetsTheFilesOfASetInTheOrderOfTheirPaths()
    {
        var seen = new List<string>();
        var app = Names.App("lists/b.json", "lists/a.json", "lists/deeper/c.json", "other/d.json");

        var run = await UpgradeRun.Of(app, AddsToEach("one", seen));

        Assert.Equal(["lists/a.json", "lists/b.json"], seen[..2]);
        Assert.Equal(["lists/a.json", "lists/b.json"], run.Step("one").ChangedFiles.Select(path => path.Value));
        Assert.Empty(Names.In(run, "other/d.json"));
    }

    [Fact]
    public void AMigrationWaitsForOneThatEditsAFileOfASetItUses()
    {
        var graph = MigrationGraph.Build([
            Names.Adds("one file", Names.File("lists/a.json")),
            AddsToEach("the set"),
            Names.Adds("another", Names.A),
        ]);

        Assert.Equal([new Wait(0, Requirement.None, new FilePattern("lists/a.json"))], graph.WaitsFor(1));
        Assert.Empty(graph.WaitsFor(2));
    }

    [Fact]
    public async Task AFileOfASetThatCannotBeReadBlocksTheMigrationsThatDeclaredTheSet()
    {
        var seen = new List<string>();
        var app = Names.App("lists/a.json").WithFile("lists/b.json", "not json");

        var run = await UpgradeRun.Of(app, AddsToEach("one", seen));

        Assert.Empty(seen);
        Assert.Contains("lists/b.json", Assert.Single(run.Step("app.read").Findings).Message, StringComparison.Ordinal);
        Assert.Equal((StepStatus.Blocked, "app.read"), (run.Step("one").Status, run.Step("one").BlockedBy[0]));
    }

    [Fact]
    public async Task APatternWithAQuestionMarkFindsMatchingFilesInASnapshot()
    {
        var pattern = new FilePattern("a?.json");
        var app = UpgradeRun.Snapshot(Names.App("ab.json", "ac.json", "abc.json", "a.json"));
        Assert.Equal(["ab.json", "ac.json"], app.Find(pattern).Select(file => file.Path.Value));

        var read = new TestMigration(
            "read",
            migration =>
            {
                var files = migration.Reads(Names.FileSet(pattern.Value));
                migration.Runs(run =>
                    run.Report(
                        Finding.Checked("test.seen", string.Join(",", run.Read(files).Select(file => file.Path)))
                    )
                );
            }
        );

        var result = await UpgradeRun.Of(app, read);

        Assert.Equal("ab.json,ac.json", Assert.Single(result.Findings).Message);
    }
}
