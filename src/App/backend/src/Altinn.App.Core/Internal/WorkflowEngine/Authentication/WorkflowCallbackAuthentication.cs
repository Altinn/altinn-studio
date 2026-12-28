using System.Security.Claims;

namespace Altinn.App.Core.Internal.WorkflowEngine.Authentication;

/// <summary>
/// Shared constants for the workflow engine callback authentication scheme.
/// </summary>
internal static class WorkflowCallbackAuthentication
{
    /// <summary>
    /// Name of the authentication scheme that authenticates workflow engine callbacks. The resulting
    /// principal carries no Altinn user/org identity claims: it is bound to an instance via its <c>jti</c>
    /// claim and carries the actor the callback acts for.
    /// </summary>
    public const string Scheme = "WorkflowEngineCallback";

    /// <summary>
    /// Whether <paramref name="user"/> was authenticated by the workflow engine callback scheme.
    /// </summary>
    public static bool IsCallback(ClaimsPrincipal? user) =>
        string.Equals(user?.Identity?.AuthenticationType, Scheme, StringComparison.Ordinal);
}
