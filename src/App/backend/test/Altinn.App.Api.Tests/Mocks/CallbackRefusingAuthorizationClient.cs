using System.Security.Claims;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Api.Tests.Mocks;

/// <summary>
/// The access management of an app whose policy gives users an action, but not the app itself in a workflow
/// engine callback.
/// </summary>
internal sealed class CallbackRefusingAuthorizationClient : IAuthorizationClient
{
    private readonly AuthorizationMock _users = new();

    private static bool IsCallback(ClaimsPrincipal user) =>
        user.Identity?.AuthenticationType == WorkflowCallbackAuthentication.Scheme;

    public Task<List<Altinn.Platform.Register.Models.Party>?> GetPartyList(
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) => _users.GetPartyList(authenticationMethod, cancellationToken);

    public Task<bool?> ValidateSelectedParty(
        int partyId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) => _users.ValidateSelectedParty(partyId, authenticationMethod, cancellationToken);

    public Task<bool> AuthorizeAction(
        Altinn.App.Core.Models.AppIdentifier appIdentifier,
        Altinn.App.Core.Models.InstanceIdentifier instanceIdentifier,
        ClaimsPrincipal user,
        string action,
        string? taskId = null,
        CancellationToken cancellationToken = default
    ) =>
        IsCallback(user)
            ? Task.FromResult(false)
            : _users.AuthorizeAction(appIdentifier, instanceIdentifier, user, action, taskId, cancellationToken);

    public async Task<Dictionary<string, bool>> AuthorizeActions(
        Instance instance,
        ClaimsPrincipal user,
        List<string> actions,
        CancellationToken cancellationToken = default
    ) =>
        IsCallback(user)
            ? actions.ToDictionary(action => action, _ => false)
            : await _users.AuthorizeActions(instance, user, actions, cancellationToken);

    public Task<List<string>> GetKeyRoleOrganizationParties(
        int userId,
        List<string> orgNumbers,
        CancellationToken cancellationToken = default
    ) => _users.GetKeyRoleOrganizationParties(userId, orgNumbers, cancellationToken);
}
