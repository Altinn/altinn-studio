using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class NuGetLockFileTests
{
    private const string OldLock = """{"version":1,"dependencies":{"net10.0":{}}}""";
    private const string NewLock = """{"version":1,"dependencies":{"net11.0":{}}}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyRepairCanPublishTheProjectLock(bool alreadyExists)
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project />");
        if (alreadyExists)
            app.Write(AppPaths.PackagesLockFileName, OldLock);
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var path = Path.Join(workspace.Root, AppPaths.App, AppPaths.PackagesLockFileName);

        var analysis = NuGetLockFile.Capture(workspace.Root, AppPaths.Project);
        File.WriteAllText(path, NewLock);
        analysis.Collect(null);
        Assert.Empty(workspace.InspectCandidate(token).Changes);
        Assert.Equal(alreadyExists, File.Exists(path));

        var repair = NuGetLockFile.Capture(workspace.Root, Path.Join(workspace.Root, AppPaths.Project));
        File.WriteAllText(path, NewLock);
        repair.Collect(
            (file, before, after) => workspace.RecordExternalWrite("project.dependencies", file, before, after)
        );

        var candidate = workspace.InspectCandidate(token);
        var change = Assert.Single(candidate.Changes);
        Assert.Equal(["project.dependencies"], change.Owners);
        Assert.Equal(alreadyExists, File.Exists(Path.Join(app.Root, change.Path)));
        workspace.Apply(candidate, token);
        Assert.Equal(NewLock, app.Read(AppPaths.PackagesLockFileName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("""{"version":1,"dependencies":false}""")]
    public void RejectsDeletionAndMalformedToolOutput(string? output)
    {
        using var app = new TempAppFolder();
        var path = app.Write(AppPaths.PackagesLockFileName, OldLock);
        var capture = NuGetLockFile.Capture(app.Root, AppPaths.Project);
        if (output is null)
            File.Delete(path);
        else
            File.WriteAllText(path, output);
        Assert.Throws<InvalidDataException>(() => capture.Collect((_, _, _) => { }));
    }

    [Fact]
    public void NeitherEarlierWritesNorOtherFilesCanBeClaimedByRestore()
    {
        using var app = new TempAppFolder();
        app.Write(AppPaths.PackagesLockFileName, OldLock);
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var path = Path.Join(workspace.Root, AppPaths.App, AppPaths.PackagesLockFileName);
        File.WriteAllText(path, NewLock);
        var capture = NuGetLockFile.Capture(workspace.Root, AppPaths.Project);
        File.WriteAllText(path, OldLock);
        Assert.Throws<InvalidDataException>(() =>
            capture.Collect((file, before, after) => workspace.RecordExternalWrite("restore", file, before, after))
        );

        File.WriteAllText(path, OldLock);
        capture = NuGetLockFile.Capture(workspace.Root, AppPaths.Project);
        File.WriteAllText(path, NewLock);
        File.WriteAllText(Path.Join(workspace.Root, "other.json"), NewLock);
        capture.Collect((file, before, after) => workspace.RecordExternalWrite("restore", file, before, after));
        Assert.Throws<InvalidDataException>(() => workspace.InspectCandidate(token));
    }

    [Fact]
    public void CapturesAndPublishesSiblingProjectLockFiles()
    {
        using var app = new TempAppFolder();
        app.Write("App.csproj", "<Project />");
        app.Write("../Shared/Shared.csproj", "<Project />");
        app.Write("../Shared/" + AppPaths.PackagesLockFileName, OldLock);
        var token = TestContext.Current.CancellationToken;
        using var workspace = UpgradeWorkspace.Create(app.Root, token);
        var siblingLock = Path.Join(workspace.Root, "Shared", AppPaths.PackagesLockFileName);

        var analysis = NuGetLockFile.Capture(workspace.Root, AppPaths.Project);
        File.WriteAllText(siblingLock, NewLock);
        analysis.Collect(null);
        Assert.Empty(workspace.InspectCandidate(token).Changes);
        Assert.Equal(OldLock, File.ReadAllText(siblingLock));

        var repair = NuGetLockFile.Capture(workspace.Root, AppPaths.Project);
        File.WriteAllText(siblingLock, NewLock);
        repair.Collect(
            (file, before, after) => workspace.RecordExternalWrite("project.dependencies", file, before, after)
        );
        var candidate = workspace.InspectCandidate(token);
        var change = Assert.Single(candidate.Changes);
        Assert.Equal("Shared/" + AppPaths.PackagesLockFileName, change.Path);
        workspace.Apply(candidate, token);
        Assert.Equal(NewLock, app.Read("../Shared/" + AppPaths.PackagesLockFileName));
    }
}
