using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

/// <summary>
/// Runs migrations on an app that exists only in memory, as the engine runs them, and holds what came of it. Running
/// also checks that the migrations change nothing when run again on their own result.
/// </summary>
internal sealed class UpgradeRun
{
    private UpgradeRun(AppSnapshot result, ValueList<UpgradeStep> steps, ValueList<UpgradeProgress> progress)
    {
        Result = result;
        Steps = steps;
        Progress = progress;
    }

    public AppSnapshot Result { get; }
    public ValueList<UpgradeStep> Steps { get; }
    public ValueList<UpgradeProgress> Progress { get; }
    public IEnumerable<Finding> Findings => Steps.SelectMany(step => step.Findings);

    public static AppSnapshot Snapshot(TestApp app) =>
        AppSnapshot.Create(
            app.Paths.Select(path =>
                KeyValuePair.Create(AppPath.Parse(path), new AppFileContent(() => app.ReadBytes(path)))
            )
        );

    public static Task<UpgradeRun> Of(TestApp app, params IMigration[] migrations) => Of(app, null, migrations);

    public static Task<UpgradeRun> Of(TestApp app, Action<UpgradeProgress>? observe, params IMigration[] migrations) =>
        Of(Snapshot(app), observe, migrations);

    /// <summary>Runs on a snapshot, which can have derived values at hand that an app in memory cannot give.</summary>
    public static Task<UpgradeRun> Of(AppSnapshot app, params IMigration[] migrations) => Of(app, null, migrations);

    public static async Task<UpgradeRun> Of(
        AppSnapshot app,
        Action<UpgradeProgress>? observe,
        params IMigration[] migrations
    )
    {
        var progress = new List<UpgradeProgress>();
        var report = new Report(told =>
        {
            progress.Add(told);
            observe?.Invoke(told);
        });
        using var toolFolder = new ToolFolder();
        var scheduler = new Scheduler(
            MigrationGraph.Build(migrations),
            app,
            toolFolder,
            report,
            TestContext.Current.CancellationToken
        );
        var schedule = await scheduler.Run();
        Assert.Empty(await scheduler.ChangesOnSecondRun(schedule.Result));
        return new UpgradeRun(schedule.Result, report.Steps, [.. progress]);
    }

    public UpgradeStep Step(string id) => Steps.Single(step => step.Id == id);

    public bool Has(string path) => Result.Find(AppPath.Parse(path)) is not null;

    public byte[] Bytes(string path) =>
        (
            Result.Find(AppPath.Parse(path)) ?? throw new InvalidOperationException($"No {path}.")
        ).Content.Bytes.ToArray();

    public string Text(string path)
    {
        var file = Result.Find(AppPath.Parse(path)) ?? throw new InvalidOperationException($"No {path}.");
        return TextContent.TryDecode(file.Content.Bytes.Span, out var text)
            ? text.Value
            : throw new InvalidOperationException($"{path} is not UTF-8.");
    }
}
