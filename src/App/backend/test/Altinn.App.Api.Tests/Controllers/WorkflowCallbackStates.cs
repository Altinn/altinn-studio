using Altinn.App.Core.Internal.WorkflowEngine;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Api.Tests.Controllers;

internal static class WorkflowCallbackStates
{
    /// <summary>
    /// The JSON of a callback state the app returned, verified and, since the test host runs as production,
    /// decrypted.
    /// </summary>
    public static string OpenCallbackState(this IServiceProvider services, string state) =>
        services
            .GetRequiredService<WorkflowDataEncryptor>()
            .Unprotect(
                services.GetRequiredService<WorkflowStateSigner>().Verify(state, SigningDomain.CallbackState),
                WorkflowDataKind.CallbackState
            );
}
