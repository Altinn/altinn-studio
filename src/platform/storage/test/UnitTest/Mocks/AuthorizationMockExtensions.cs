using System.Threading.Tasks;
using Altinn.Platform.Storage.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq.Language.Flow;

namespace Moq;

internal static class AuthorizationMockExtensions
{
    /// <summary>
    /// Answers an authorization setup with no problem when <paramref name="authorized"/> is true, and
    /// with a 403 problem otherwise.
    /// </summary>
    public static IReturnsResult<TMock> ReturnsAuthorization<TMock>(
        this ISetup<TMock, Task<ProblemDetails?>> setup,
        bool authorized
    )
        where TMock : class =>
        setup.ReturnsAsync(authorized ? null : AuthorizationProblems.Forbidden());
}
