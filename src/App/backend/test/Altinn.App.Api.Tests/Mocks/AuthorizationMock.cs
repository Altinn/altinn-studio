using System.Security.Claims;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Models;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Models;
using Authorization.Platform.Authorization.Models;

namespace Altinn.App.Api.Tests.Mocks;

public class AuthorizationMock : IAuthorizationClient
{
    public Task<List<Party>?> GetPartyList(
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        return Task.FromResult<List<Party>?>([]);
    }

    public Task<bool?> ValidateSelectedParty(
        int partyId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    )
    {
        return Task.FromResult<bool?>(true);
    }

    /// <summary>
    /// Mock method that returns false for actions ending with _unauthorized, and true for all other actions. Like the
    /// real decision point, it refuses the app itself in a workflow engine callback, whose principal has no user or
    /// org claims for a policy to match.
    /// </summary>
    /// <param name="appIdentifier"></param>
    /// <param name="instanceIdentifier"></param>
    /// <param name="user"></param>
    /// <param name="action"></param>
    /// <param name="taskId"></param>
    /// <returns></returns>
    /// <exception cref="NotImplementedException"></exception>
    public async Task<bool> AuthorizeAction(
        AppIdentifier appIdentifier,
        InstanceIdentifier instanceIdentifier,
        ClaimsPrincipal user,
        string action,
        string? taskId = null,
        CancellationToken cancellationToken = default
    )
    {
        await Task.CompletedTask;
        if (WorkflowCallbackAuthentication.IsCallback(user) || action.EndsWith("_unauthorized"))
        {
            return false;
        }

        return true;
    }

    public async Task<Dictionary<string, bool>> AuthorizeActions(
        Instance instance,
        ClaimsPrincipal user,
        List<string> actions,
        CancellationToken cancellationToken = default
    )
    {
        await Task.CompletedTask;
        Dictionary<string, bool> authorizedActions = new Dictionary<string, bool>();
        foreach (var action in actions)
        {
            if (WorkflowCallbackAuthentication.IsCallback(user) || action.EndsWith("_unauthorized"))
            {
                authorizedActions.Add(action, false);
            }
            else
            {
                authorizedActions.Add(action, true);
            }
        }

        return authorizedActions;
    }

    public Task<List<Role>> GetRoles(int userId, int partyId)
    {
        if (userId == 1 && partyId == 1)
        {
            return Task.FromResult<List<Role>>([]);
        }

        return Task.FromResult(
            new List<Role>
            {
                new() { Type = "roleType", Value = "roleValue" },
            }
        );
    }

    public Task<List<string>> GetKeyRoleOrganizationParties(
        int userId,
        List<string> orgNumbers,
        CancellationToken cancellationToken = default
    )
    {
        throw new NotImplementedException();
    }
}
