using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.WorkflowEngine.Authentication;

/// <summary>
/// Provides the secret(s) used for signing and validating workflow engine callback JWT tokens.
/// </summary>
internal interface IWorkflowCallbackSecretProvider
{
    /// <summary>
    /// Gets the code that signs callback tokens and state and that encrypts workflow data: the newest unexpired code
    /// issued at least <see cref="WorkflowCallbackSecretProvider.CodeSettleTime"/> ago, or the newest unexpired code
    /// while none is, such as right after the app's first code was issued.
    /// </summary>
    AppCode GetSigningSecret();

    /// <summary>
    /// Gets the currently available secrets for validation (supports rotation).
    /// </summary>
    IReadOnlyList<AppCode> GetValidationSecrets();
}

/// <inheritdoc />
/// <remarks>
/// The operator issues a new code ahead of the current one's rotation, and pods load the mounted secret at different
/// times. Signing with a new code only once every pod has had time to load it keeps a callback from landing on a pod
/// that cannot validate its token, and makes all pods switch at the same moment, so a retried enqueue encrypts its
/// payloads the same way.
/// </remarks>
internal sealed class WorkflowCallbackSecretProvider(
    IOptionsMonitor<AppCodesSettings> options,
    TimeProvider? timeProvider = null
) : IWorkflowCallbackSecretProvider
{
    /// <summary>
    /// How long a new code waits before it signs: far longer than a mounted secret takes to reach every pod.
    /// </summary>
    internal static readonly TimeSpan CodeSettleTime = TimeSpan.FromHours(1);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private const string NotConfiguredMessage =
        "AppCodes:WorkflowEngineCallback is not configured. Ensure the app-codes secret is mounted.";

    /// <inheritdoc />
    public AppCode GetSigningSecret()
    {
        var codes = options.CurrentValue.WorkflowEngineCallback;
        if (codes is null or { Count: 0 })
            throw new WorkflowCallbackSecretNotFoundException(NotConfiguredMessage);

        // A code may expire while the host is running; never sign with an expired code.
        DateTimeOffset now = _timeProvider.GetUtcNow();
        List<AppCode> unexpired = codes.FindAll(c => c.ExpiresAt > now);
        return unexpired.Where(c => c.IssuedAt <= now - CodeSettleTime).MaxBy(c => c.IssuedAt)
            ?? unexpired.MaxBy(c => c.IssuedAt)
            ?? throw new WorkflowCallbackSecretNotFoundException(
                "AppCodes:WorkflowEngineCallback contains only expired codes. At least one non-expired code is "
                    + "required to sign callback tokens."
            );
    }

    /// <inheritdoc />
    public IReadOnlyList<AppCode> GetValidationSecrets()
    {
        var codes = options.CurrentValue.WorkflowEngineCallback;
        if (codes is null or { Count: 0 })
            throw new WorkflowCallbackSecretNotFoundException(NotConfiguredMessage);
        return codes;
    }
}
