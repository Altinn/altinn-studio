using System.Security.Claims;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Moq;

namespace LocalTest.Tests.Storage;

internal static class AuthorizationMockExtensions
{
    /// <summary>
    /// Answers <see cref="IAuthorization.IsCalledByApp"/> as <see cref="AuthorizationService"/> does: the caller's org
    /// is the instance's org.
    /// </summary>
    public static Mock<IAuthorization> SetupIsCalledByApp(
        this Mock<IAuthorization> authorization,
        ClaimsPrincipal user
    )
    {
        authorization
            .Setup(service => service.IsCalledByApp(It.IsAny<Instance>()))
            .Returns((Instance instance) => user.GetOrg() is { } org && org == instance.Org);
        return authorization;
    }
}
