using System.Reflection;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Tests.TestUtils;

namespace Altinn.App.Core.Tests.Internal.App;

/// <summary>
/// Every test app in the test projects loads and parses, so that a change to the parsers that would stop one of
/// them from starting fails here, with the app's name and every problem, rather than in a test about something else.
/// </summary>
public class TestAppsLoadTests
{
    private const string ScenariosFolder = "_scenarios";

    private static readonly string[] _skippedFolders = ["bin", "obj", "node_modules", ".git"];

    /// <summary>
    /// The folder with the test projects.
    /// </summary>
    private static readonly string _testRoot =
        Path.GetDirectoryName(PathUtils.GetCoreTestsPath())
        ?? throw new DirectoryNotFoundException("The test projects folder was not found");

    /// <summary>
    /// The runtime values that turn on everything the parsers can depend on: every feature flag, and
    /// RequiredValidation, so that every layout check runs.
    /// </summary>
    private static readonly AppRuntimeValues _everythingOn = new(
        typeof(FeatureFlags)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToDictionary(f => (string)f.GetRawConstantValue()!, _ => true),
        [],
        RequiredValidation: true
    );

    /// <summary>
    /// The folders below the test projects with a <c>config/applicationmetadata.json</c>, relative to
    /// <see cref="_testRoot"/> with '/' separators.
    /// </summary>
    public static TheoryData<string> AppFolders() => [.. FindAppFolders()];

    private static List<string> FindAppFolders()
    {
        var folders = new List<string>();
        Find(new DirectoryInfo(_testRoot));
        folders.Sort(StringComparer.Ordinal);
        return folders;

        void Find(DirectoryInfo directory)
        {
            if (File.Exists(Path.Join(directory.FullName, AppFilesLoader.ApplicationMetadataPath)))
            {
                folders.Add(Path.GetRelativePath(_testRoot, directory.FullName).Replace('\\', '/'));
            }

            foreach (var child in directory.EnumerateDirectories())
            {
                if (!_skippedFolders.Contains(child.Name, StringComparer.Ordinal))
                {
                    Find(child);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(AppFolders))]
    public void The_test_app_loads_and_parses(string appFolder)
    {
        var app = Read(appFolder);

        // The exception lists every problem in the app
        var parsed = app.Parse(_everythingOn);

        Assert.NotNull(parsed.ApplicationMetadata.Id);
    }

    [Fact]
    public void The_test_apps_are_found()
    {
        var folders = FindAppFolders();

        Assert.Contains("Altinn.App.Api.Tests/Data/apps/tdd/demo-app", folders);
        Assert.Contains("Altinn.App.Integration.Tests/_testapps/basic/App", folders);
        Assert.Contains("Altinn.App.Integration.Tests/_testapps/basic/_scenarios/payment", folders);
    }

    /// <summary>
    /// The files of a test app. A scenario of an integration test app has only the files it overrides, so it is read
    /// on top of the app, as the integration test fixture copies its config, models and ui folders over the app's.
    /// </summary>
    private static TestApp Read(string appFolder)
    {
        var directory = new DirectoryInfo(Path.Join(_testRoot, appFolder));
        if (directory.Parent?.Name != ScenariosFolder)
        {
            return TestApp.FromDirectory(directory.FullName);
        }

        var baseApp = Path.Join(directory.Parent.Parent!.FullName, "App");
        var app = TestApp.FromDirectory(baseApp);
        var scenario = TestApp.FromDirectory(directory.FullName);
        foreach (var path in scenario.Paths)
        {
            if (
                path.StartsWith("config/", StringComparison.Ordinal)
                || path.StartsWith("models/", StringComparison.Ordinal)
                || path.StartsWith("ui/", StringComparison.Ordinal)
            )
            {
                app = app.With(path, scenario[path]!.Value.ToArray());
            }
        }

        return app;
    }
}
