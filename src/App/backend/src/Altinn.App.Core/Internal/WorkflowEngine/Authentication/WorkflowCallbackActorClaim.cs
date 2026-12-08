using System.Security.Claims;
using System.Text.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;

namespace Altinn.App.Core.Internal.WorkflowEngine.Authentication;

/// <summary>
/// The actor as the callback token carries it: the JSON of <see cref="Actor"/> in one claim.
/// </summary>
internal static class WorkflowCallbackActorClaim
{
    internal static string Serialize(Actor actor) => JsonSerializer.Serialize(actor);

    /// <summary>
    /// The actor in <paramref name="claimValue"/>, or <c>null</c> when it is missing or cannot be read as JSON.
    /// </summary>
    internal static Actor? Deserialize(string? claimValue)
    {
        if (string.IsNullOrEmpty(claimValue))
            return null;

        try
        {
            return JsonSerializer.Deserialize<Actor>(claimValue);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The actor of a principal the callback authentication handler built, which always carries one.
    /// </summary>
    internal static Actor Read(ClaimsPrincipal? principal) =>
        Deserialize(principal?.FindFirst(JwtClaimTypes.WorkflowCallback.Actor)?.Value)
        ?? throw new InvalidOperationException("The workflow callback principal carries no actor.");
}
