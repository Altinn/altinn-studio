using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>The upgrade of a forms app from v8 to v9 of the app library.</summary>
internal sealed class V8ToV9Upgrade : IUpgrade
{
    public Task<Finding?> Preflight(string appFolder, CancellationToken token) => Task.FromResult<Finding?>(null);

    public IReadOnlyList<IMigration> Migrations(AppDescription source) =>
        [
            new DataTypes(),
            new TextResources(),
            new ProcessTasks(),
            // Before every migration that reads the tasks of the process, so that they read them as v9 does.
            new LegacyTaskTypes(),
            new ServiceTaskElements(),
            new ObsoleteSettings(),
            new TextResourceKeys(),
            new RequiredIndicatorTexts(),
            new DataTypeTaskIds(),
        ];

    public Finding? Verify(AppDescription before, AppDescription after) => null;
}
