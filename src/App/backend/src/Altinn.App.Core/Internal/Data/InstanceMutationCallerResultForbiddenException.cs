using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;

namespace Altinn.App.Core.Internal.Data;

// Storage returns the same 403 for a missing owner claim and for other denied permissions.
internal sealed class InstanceMutationCallerResultForbiddenException : Exception
{
    public InstanceMutationCallerResultForbiddenException(
        StorageAuthenticationMethod authenticationMethod,
        PlatformHttpException innerException
    )
        : base(
            $"Storage refused the step's save with 403 Forbidden. The save went out with "
                + $"{Describe(authenticationMethod)}, because the step changed a data type that "
                + "IInstanceDataAccessor.OverrideAuthenticationMethod set to that method. The save carries the step's "
                + "result, which Storage takes only from a token that carries the organization that owns the instance. "
                + "If the token does not carry it, remove the override or have it use one that does. If it does, the "
                + "token lacks a right the save needs.",
            innerException
        ) { }

    private static string Describe(StorageAuthenticationMethod authenticationMethod) =>
        authenticationMethod.Request switch
        {
            AuthenticationMethod.CustomToken => "a custom token",
            _ => authenticationMethod.Request.GetType().Name,
        };
}
