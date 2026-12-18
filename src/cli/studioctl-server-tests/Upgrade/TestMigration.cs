using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>A migration made up for a test of the engine.</summary>
internal sealed class TestMigration(string id, Action<MigrationBuilder> define) : IMigration
{
    public string Id => id;
    public string Name => "The " + id;

    public void Define(MigrationBuilder migration) => define(migration);
}

/// <summary>
/// Files for tests of the engine. The engine does not care what a file means, so they are all a list of names: the
/// <c>taskIds</c> of one data type.
/// </summary>
internal static class Names
{
    public static readonly AppFile<FormsApplicationMetadataDocument> A = File("a.json");
    public static readonly AppFile<FormsApplicationMetadataDocument> B = File("b.json");
    public static readonly AppFile<FormsApplicationMetadataDocument> C = File("c.json");

    public const string None = """{"dataTypes":[{"id":"names","taskIds":[]}]}""";

    public static AppFile<FormsApplicationMetadataDocument> File(string path) =>
        new(path, FormsApplicationMetadataDocument.TryParse);

    public static AppFileSet<FormsApplicationMetadataDocument> FileSet(string pattern) =>
        new(pattern, FormsApplicationMetadataDocument.TryParse);

    public static TestApp App(params string[] paths) =>
        paths.Aggregate(TestApp.Empty(), (app, path) => app.WithFile(path, None));

    public static ValueList<string> In(FormsApplicationMetadataDocument document) =>
        new V9ApplicationMetadataParser(document).TryParse(document.DataTypes[0], out var names, out _)
            ? names.TaskIds ?? []
            : throw new InvalidOperationException("The file is not a list of names.");

    public static ValueList<string> In(UpgradeRun run, string path) =>
        FormsApplicationMetadataDocument.TryParse(TextContent.From(run.Text(path)).Encode(), out var document, out _)
            ? In(document)
            : throw new InvalidOperationException("The file is not a list of names.");

    /// <summary>Adds a name that is not there, so that doing it again changes nothing.</summary>
    public static void Add(OpenFile<FormsApplicationMetadataDocument> file, string name)
    {
        var names = In(file.Document);
        if (!names.Contains(name))
            new V9ApplicationMetadataWriter(file.Edit).SetTaskIds(file.Document.DataTypes[0], [.. names, name]);
    }

    public static TestMigration Appends() =>
        new(
            "appends",
            migration =>
            {
                var edit = migration.Edits(A);
                migration.Runs(run =>
                {
                    var file = run.Open(edit) ?? throw new InvalidOperationException("No file.");
                    var names = In(file.Document);
                    new V9ApplicationMetadataWriter(file.Edit).SetTaskIds(
                        file.Document.DataTypes[0],
                        [.. names, "more"]
                    );
                });
            }
        );

    /// <summary>A migration that adds a name to a file.</summary>
    public static TestMigration Adds(string id, AppFile<FormsApplicationMetadataDocument> to, string? name = null) =>
        new(
            id,
            migration =>
            {
                var file = migration.Edits(to);
                migration.Runs(run =>
                    Add(run.Open(file) ?? throw new InvalidOperationException("No file."), name ?? id)
                );
            }
        );
}

/// <summary>An upgrade made up for a test of the engine.</summary>
internal sealed class TestUpgrade(params IMigration[] migrations) : IUpgrade
{
    public Finding? Refusal { get; init; }
    public Func<AppDescription, Finding?> NotTaken { get; init; } = _ => null;
    public Finding? Problem { get; init; }
    public Action<VerificationRun>? Verifying { get; init; }

    public Task<Finding?> Preflight(string appFolder, CancellationToken token) => Task.FromResult(Refusal);

    public Finding? Unsupported(AppDescription source) => NotTaken(source);

    public IReadOnlyList<IMigration> Migrations() => migrations;

    public Task<Verification> Verify(AppDescription before, AppSnapshot after, VerificationRun run)
    {
        Verifying?.Invoke(run);
        return Task.FromResult(new Verification(Problem));
    }
}
