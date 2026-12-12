using Altinn.Studio.Common.Domain.App;

namespace Altinn.App.Analyzers.Tests.Fixtures;

partial class AltinnTestAppFixture
{
    private static string TestAppPath(string path) =>
        Path.Join(Directory.GetCurrentDirectory(), "testapp", path.Replace('/', Path.DirectorySeparatorChar));

    private sealed record DocumentSelector
    {
        public DocumentSelector(string path) => FilePath = TestAppPath(path);

        public string FilePath { get; }

        public override string ToString() => FilePath;
    }

    static class Content
    {
        public static readonly DocumentSelector ApplicationMetadata = new(AppPaths.Metadata);
        public static readonly DocumentSelector ModelClass = new(AppPaths.Models + "/model.cs");

        public static readonly DocumentSelector InvalidHttpContextAccessorUse = new(
            AppPaths.App + "/additional/InvalidHttpContextAccessorUse.cs"
        );

        public static readonly DocumentSelector DiscardedEFormidlingBuilder = new(
            AppPaths.App + "/additional/DiscardedEFormidlingBuilder.cs"
        );
    }
}
