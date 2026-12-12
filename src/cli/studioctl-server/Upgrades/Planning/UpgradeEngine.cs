using System.Globalization;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>The migration family selected by the caller.</summary>
public enum UpgradeTarget
{
    FrontendV4,
    BackendV8,
    V9,
}

/// <summary>The source checkout and choices that affect the content of the proposed files.</summary>
internal sealed record UpgradeRequest(
    string ProjectFolder,
    UpgradeTarget Target,
    string? StudioRoot = null,
    bool ConvertPackageReferences = false
);

/// <summary>
/// Plans against a private copy of the working files. No upgrade writes back to the source until
/// the caller explicitly applies the returned plan. Dispose the plan after inspection or application.
/// </summary>
internal sealed class UpgradeEngine
{
    public const string MinimumV9SdkVersion = "11.0.100";
    private readonly Func<string, string, CancellationToken, Task<string?>> _findSdkProblem;

    public UpgradeEngine()
        : this(V9SdkRequirement.FindProblem) { }

    /// <summary>Use a host-specific SDK check. Return null when the SDK selected in a directory meets the minimum.</summary>
    public UpgradeEngine(Func<string, string, CancellationToken, Task<string?>> findSdkProblem)
    {
        ArgumentNullException.ThrowIfNull(findSdkProblem);
        _findSdkProblem = findSdkProblem;
    }

    /// <summary>
    /// Inspect the working files and compute a proposal without modifying the checkout. The caller
    /// owns the returned plan and must dispose it even if a prerequisite prevents application.
    /// </summary>
    public Task<UpgradePlan> Plan(
        UpgradeRequest request,
        Action<UpgradeProgress>? progress = null,
        CancellationToken cancellationToken = default
    ) => Plan(new UpgradeTrace(progress), request, cancellationToken);

    internal async Task<UpgradePlan> Plan(
        UpgradeTrace trace,
        UpgradeRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProjectFolder);
        if (!Enum.IsDefined(request.Target))
            throw new ArgumentOutOfRangeException(nameof(request), request.Target, "Unsupported upgrade target.");
        cancellationToken.ThrowIfCancellationRequested();
        var source = Path.GetFullPath(request.ProjectFolder);
        var report = new UpgradeReport { Trace = trace };
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        UpgradeWorkspace? workspace = null;
        try
        {
            if (request.Target == UpgradeTarget.V9)
            {
                using var sdk = trace.Start(UpgradePhase.Inspect, UpgradeOperation.CheckSdk, cancellationToken);
                if (await CheckSdk(source, cancellationToken) is { } problem)
                {
                    sdk.End(UpgradeActivityState.Unavailable);
                    return new UpgradePlan(UpgradeOutcome.Refused, report, "", problem);
                }
                sdk.End();
            }

            using (var copy = trace.Start(UpgradePhase.Inspect, UpgradeOperation.Copy, cancellationToken))
            {
                workspace = UpgradeWorkspace.Create(source, cancellationToken);
                copy.End();
            }
            var outcome = await UpgradeMigrations.Run(
                request with
                {
                    ProjectFolder = source,
                },
                workspace,
                output,
                error,
                report,
                cancellationToken
            );
            cancellationToken.ThrowIfCancellationRequested();
            UpgradeCandidate? candidate = null;
            if (report.CanApply && outcome is UpgradeOutcome.Completed or UpgradeOutcome.Manual)
            {
                using var verify = trace.Start(UpgradePhase.Verify, UpgradeOperation.Verify, cancellationToken);
                candidate = workspace.InspectCandidate(cancellationToken, request.Target == UpgradeTarget.V9);
                verify.End();
            }
            else
                trace.Omit(UpgradePhase.Verify, UpgradeOperation.Verify, UpgradeActivityState.NotRun);

            var plan = new UpgradePlan(outcome, report, output.ToString(), error.ToString(), workspace, candidate);
            if (candidate is not null)
                workspace = null; // Ownership transfers only after a verified plan has been constructed.
            return plan;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await error.WriteLineAsync(FileAccessDiagnostics.Describe(ex));
            return new UpgradePlan(UpgradeOutcome.Failed, report, output.ToString(), error.ToString(), workspace);
        }
        finally
        {
            workspace?.Dispose();
        }
    }

    private async Task<string?> CheckSdk(string source, CancellationToken cancellationToken)
    {
        var project = Path.Combine(source, AppPaths.Project);
        if (!File.Exists(project))
            throw new FileNotFoundException($"Project file does not exist: {project}");

        // SDK selection can differ between the upgrade and the directory used to run the app.
        foreach (var directory in new[] { source, Path.GetDirectoryName(project) ?? source })
        {
            if (await _findSdkProblem(directory, MinimumV9SdkVersion, cancellationToken) is { } problem)
                return problem;
        }
        return null;
    }
}
