using System.Text.RegularExpressions;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// What the design of the upgrade engine rules out, checked on its source. The engine is the files directly in the
/// folder. An upgrade and its migrations are in a folder of their own beneath it.
/// </summary>
public sealed partial class DesignTests
{
    private const string Shared = "Forms";

    private static readonly string _root = Root();

    public static TheoryData<string> AllFiles => [.. Files(SearchOption.AllDirectories)];

    public static TheoryData<string> MigrationFiles =>
        [.. Files(SearchOption.AllDirectories).Except(Files(SearchOption.TopDirectoryOnly))];

    [Theory]
    [MemberData(nameof(AllFiles))]
    public void TheEngineAndMigrationsDoNotReferToTheHost(string file)
    {
        Assert.DoesNotMatch(HostNamespace(), File.ReadAllText(Path.Combine(_root, file)));
    }

    /// <summary>
    /// A migration gets its files from the engine as documents, and changes them through writers. It does not read or
    /// write files, take a document apart as JSON, start programs or look at the machine it runs on. It gets the
    /// description of the app from the engine too, and does not read one itself.
    /// </summary>
    [Theory]
    [MemberData(nameof(MigrationFiles))]
    public void AMigrationReachesTheAppOnlyThroughWhatItDeclared(string file)
    {
        Assert.DoesNotMatch(OutsideTheApp(), File.ReadAllText(Path.Combine(_root, file)));
    }

    /// <summary>
    /// An upgrade is a folder, and what several upgrades share is in <c>Forms</c>. An upgrade uses the engine and
    /// what is shared, never another upgrade, and what is shared uses no upgrade.
    /// </summary>
    [Theory]
    [MemberData(nameof(MigrationFiles))]
    public void AnUpgradeRefersToNoOtherUpgrade(string file)
    {
        var own = file.Split(Path.DirectorySeparatorChar)[0];

        var others = UpgradeNamespace()
            .Matches(File.ReadAllText(Path.Combine(_root, file)))
            .Select(match => match.Groups[1].Value)
            .Where(folder => folder != own && folder != Shared && Directory.Exists(Path.Combine(_root, folder)))
            .Distinct();

        Assert.Empty(others);
    }

    [Fact]
    public void TheChecksFindWhatTheyAreFor()
    {
        Assert.NotEmpty(MigrationFiles);
        Assert.Contains(Files(SearchOption.AllDirectories), file => file.StartsWith(Shared, StringComparison.Ordinal));
        Assert.Equal("V8ToV9", UpgradeNamespace().Match("using Altinn.Studio.Cli.Upgrade.V8ToV9;").Groups[1].Value);
        Assert.Matches(HostNamespace(), "using Altinn.Studio.StudioctlServer.Studioctl;");
        Assert.DoesNotMatch(HostNamespace(), "using Altinn.Studio.StudioctlServer.Platform;");
        Assert.DoesNotMatch(HostNamespace(), "using Altinn.Studio.Cli.Upgrade.V8ToV9;");
        foreach (
            var forbidden in new[]
            {
                "File.ReadAllText(path)",
                "Path.Combine(root, name)",
                "new FileInfo(path)",
                "JsonNode.Parse(text)",
                "using System.Text.Json;",
                "System.Text.Json.JsonDocument.Parse(text)",
                "System.Text.Json.Serialization.JsonConverter",
                "NanoJsonReader reader",
                "Process.Start(tool)",
                "Environment.GetEnvironmentVariable(name)",
                "using System.IO;",
                "System.IO.File.Delete(path)",
                "var reader = new AppDescriptionReader();",
            }
        )
            Assert.Matches(OutsideTheApp(), forbidden);
        Assert.DoesNotMatch(
            OutsideTheApp(),
            "run.Report(Finding.Unreadable(file.Path, problem)); var value = file.Path.Value;"
        );
        // A migration can name a namespace or a type of the framework that the code of an app uses.
        // It can also name the serialization attributes it writes into the code of an app.
        Assert.DoesNotMatch(OutsideTheApp(), "[System.Text.Json.Serialization.JsonPropertyName(\"id\")]");
        Assert.DoesNotMatch(
            OutsideTheApp(),
            "[System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]"
        );
        Assert.DoesNotMatch(OutsideTheApp(), "TypeNames.Written(\"System.IO.MemoryStream\", at, semantics, names)");
    }

    private static IEnumerable<string> Files(SearchOption depth) =>
        Directory.EnumerateFiles(_root, "*.cs", depth).Select(file => Path.GetRelativePath(_root, file)).Order();

    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var candidate = Path.Combine(folder.FullName, "studioctl-server", "Upgrade");
            if (Directory.Exists(candidate))
                return candidate;
        }
        throw new DirectoryNotFoundException("The source of the upgrade engine is not above the tests.");
    }

    [GeneratedRegex(@"Altinn\.Studio\.StudioctlServer\.Studioctl\b")]
    private static partial Regex HostNamespace();

    [GeneratedRegex(@"Altinn\.Studio\.Cli\.Upgrade\.(\w+)")]
    private static partial Regex UpgradeNamespace();

    [GeneratedRegex(
        @"(?<![.\w])(File|Directory|Path|Environment|Process)\.|\b(FileInfo|DirectoryInfo|FileStream|StreamReader|StreamWriter)\b"
            + @"|using\s+(static\s+)?System\.IO\b|System\.IO\.(File|Directory|Path)\w*\b|System\.Text\.Json(?!\.Serialization\b)|System\.Diagnostics\.Process|\bJson(Node|Object|Array|Value|Document|Element|Serializer|Converter)\b|\bNanoJson|\bAppDescriptionReader\b"
    )]
    private static partial Regex OutsideTheApp();
}
