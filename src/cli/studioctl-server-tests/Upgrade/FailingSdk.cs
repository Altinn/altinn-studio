using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.Upgrade;

internal sealed class FailingSdk(string root, bool appSdkFails)
{
    private readonly List<(string Directory, NuGetVersion MinimumVersion, CancellationToken Token)> _calls = [];

    public Task<DotnetSdk> Probe(string directory, NuGetVersion minimum, CancellationToken token)
    {
        _calls.Add((directory, minimum, token));
        return Task.FromResult<DotnetSdk>(
            appSdkFails && directory == root
                ? new DotnetSdk.Compatible(minimum)
                : new DotnetSdk.StartFailed("SDK requirement failed.")
        );
    }

    public void AssertProbes()
    {
        var expectedDirectories = appSdkFails ? new[] { root, Path.Combine(root, AppPaths.App) } : new[] { root };
        Assert.Equal(expectedDirectories, _calls.Select(call => call.Directory));
        Assert.All(
            _calls,
            call =>
            {
                Assert.Equal(V8ToV9Upgrade.MinimumSdk, call.MinimumVersion);
                Assert.Equal(TestContext.Current.CancellationToken, call.Token);
            }
        );
    }
}
