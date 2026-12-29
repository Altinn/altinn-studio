using Altinn.App.Core.Internal.App;

namespace Altinn.App.Core.Tests.Internal.App;

public sealed class AppFilesAccessorTests
{
    [Fact]
    public void The_parsed_files_are_the_current_snapshot()
    {
        var files = TestApp.Files().Load();

        var accessor = new AppFilesAccessor(files);

        Assert.Same(files, accessor.Current);
        Assert.Same(accessor.Current, accessor.Parsed.Files);
    }

    [Fact]
    public void Update_replaces_the_snapshot_and_the_parsed_files_together()
    {
        var app = TestApp.Files();
        var accessor = app.Accessor();
        var initial = accessor.Parsed;
        var files = app.Load();

        accessor.Update(files);

        Assert.Same(files, accessor.Current);
        Assert.Same(files, accessor.Parsed.Files);
        Assert.NotSame(initial, accessor.Parsed);
    }
}
