using System.Runtime.Versioning;
using System.Text;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class Utf8TextFileTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Write_ReplacesWhatTheFileHolds_AndLeavesNoOtherFile(bool withBom)
    {
        var file = _app.Write("config/file.txt", "before");

        await Utf8TextFile.Write(file, "æfter", withBom);

        var bytes = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        Assert.Equal(
            withBom ? [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("æfter")] : Encoding.UTF8.GetBytes("æfter"),
            bytes
        );
        Assert.Equal(["file.txt"], Directory.GetFiles(FolderOf(file)).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Write_CreatesAFileThatIsNotThere()
    {
        var file = Path.Combine(_app.Root, "new.txt");

        await Utf8TextFile.Write(file, "text", withBom: false);

        Assert.Equal("text", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AWriteThatFails_LeavesTheFileAsItWas()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            Assert.Skip("Needs a folder that takes no new file.");

        var file = _app.Write("config/file.txt", "before");
        var folder = FolderOf(file);
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                Utf8TextFile.Write(file, "after", withBom: false)
            );

            Assert.Equal("before", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.SetUnixFileMode(folder, mode);
        }

        Assert.Equal(["file.txt"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Write_KeepsTheModeOfTheFile_AndALinkToIt()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("Needs file modes and links that any user can make.");

        var file = _app.Write("config/file.txt", "before");
        const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(file, Mode);
        var link = Path.Combine(_app.Root, "link.txt");
        File.CreateSymbolicLink(link, file);

        await Utf8TextFile.Write(link, "after", withBom: false);

        Assert.Equal("after", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal(Mode, File.GetUnixFileMode(file));
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }

    private static string FolderOf(string file) =>
        Path.GetDirectoryName(file) ?? throw new InvalidOperationException("The file is in no folder.");
}
