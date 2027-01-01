using Altinn.App.Core.Internal.App;

namespace Altinn.App.Core.Tests.Internal.App;

public sealed class ParsedAppFilesTests
{
    [Fact]
    public void Parse_keeps_the_snapshot_and_has_no_diagnostics()
    {
        var files = TestApp.Files().Load();

        var parsed = ParsedAppFiles.Parse(files);

        Assert.Same(files, parsed.Files);
        Assert.Empty(parsed.Diagnostics);
    }
}
