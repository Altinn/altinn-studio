using Altinn.Studio.Common.Domain.App;

namespace Altinn.App.Analyzers.Tests.Fixtures;

// Roslyn supplies absolute paths. All in-memory files for one app must share the same project root.
internal static class AnalyzerApp
{
    private const string Root = "/repo/";

    internal const string Process = Root + AppPaths.Process;
    internal const string Policy = Root + AppPaths.Policy;
    internal const string Metadata = Root + AppPaths.Metadata;
    internal const string UiSettings = Root + AppPaths.UiSettings;
    internal const string Texts = Root + AppPaths.Texts;

    internal static string TaskSettings(string folder) => Root + AppPaths.TaskSettings(folder);

    internal static string Layout(string folder, string page) =>
        $"{Root}{AppPaths.Ui}/{folder}/{AppPaths.LayoutsFolderName}/{page}.json";
}
