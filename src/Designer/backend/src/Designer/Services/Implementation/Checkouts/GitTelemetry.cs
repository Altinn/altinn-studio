using System;
using System.Diagnostics;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Telemetry;

namespace Altinn.Studio.Designer.Services.Implementation.Checkouts;

/// <summary>
/// The spans of git operations.
/// </summary>
internal static class GitTelemetry
{
    /// <summary>
    /// Runs a git operation in a span of its own, and records its failure on the span.
    /// </summary>
    public static T Trace<T>(string operation, AltinnRepoContext repo, Func<Activity?, T> run)
    {
        using Activity? activity = ServiceTelemetry.Source.StartActivity(operation);
        // The service owner, app and user are on the root span. Only the repository can differ from the request's.
        activity?.SetTag(ServiceTelemetry.Attributes.Git.Repository, $"{repo.Org}/{repo.Repo}");
        try
        {
            return run(activity);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            activity?.AddException(exception);
            activity.SetError(exception.GetType().Name);
            throw;
        }
    }

    /// <inheritdoc cref="Trace{T}"/>
    public static void Trace(string operation, AltinnRepoContext repo, Action<Activity?> run) =>
        Trace(
            operation,
            repo,
            activity =>
            {
                run(activity);
                return true;
            }
        );

    public static void SetError(this Activity? activity, string description) =>
        activity?.SetStatus(ActivityStatusCode.Error, description);

    public static void SetRepositoryStatus(this Activity? activity, RepositoryStatus status) =>
        activity?.SetTag(ServiceTelemetry.Attributes.Git.RepositoryStatus, status.ToString());
}
