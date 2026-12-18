using System.Threading.Tasks;
using Altinn.Studio.Designer.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;

namespace Altinn.Studio.Designer.Infrastructure.Authorization;

/// <summary>
/// Grants <see cref="StudioPlatformAccessRequirement"/> to members of the platform access team. Unlike the admin
/// permission, it does not depend on an org or environment in the route.
/// </summary>
public sealed class StudioPlatformAccessHandler : AuthorizationHandler<StudioPlatformAccessRequirement>
{
    private readonly IStudioPlatformAccessService _platformAccessService;

    /// <summary>
    /// Initializes a new instance of the <see cref="StudioPlatformAccessHandler"/> class.
    /// </summary>
    public StudioPlatformAccessHandler(IStudioPlatformAccessService platformAccessService)
    {
        _platformAccessService = platformAccessService;
    }

    /// <inheritdoc />
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        StudioPlatformAccessRequirement requirement
    )
    {
        // Without a logged-in user there is nobody to ask Gitea about, and the call would fail as an error.
        if (context.User?.Identity?.IsAuthenticated != true)
        {
            context.Fail();
            return;
        }

        if (await _platformAccessService.HasPlatformAccess())
        {
            context.Succeed(requirement);
        }
        else
        {
            context.Fail();
        }
    }
}
