using System.Text;
using System.Text.Json;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Altinn.App.Core.Internal.WorkflowEngine.Authentication;

/// <summary>
/// Generates the JWT carried through the workflow engine and replayed on every callback.
/// </summary>
internal interface IWorkflowCallbackTokenGenerator
{
    /// <summary>
    /// Generates a signed JWT bound to <paramref name="instanceGuid"/>, carrying <paramref name="actor"/>, and bound to
    /// the app commands in <paramref name="workflows"/>: the callbacks the enqueue it rides on can make.
    /// The token is signed with the <c>WorkflowEngineCallback</c> code that
    /// <see cref="IWorkflowCallbackSecretProvider.GetSigningSecret"/> picks, and expires when that code expires.
    /// </summary>
    string GenerateToken(Guid instanceGuid, Actor actor, IEnumerable<WorkflowRequest> workflows);
}

/// <inheritdoc />
internal sealed class WorkflowCallbackTokenGenerator : IWorkflowCallbackTokenGenerator
{
    private static readonly JsonSerializerOptions _commandDataOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly TimeProvider _timeProvider;
    private readonly IWorkflowCallbackSecretProvider _secretProvider;

    public WorkflowCallbackTokenGenerator(
        IWorkflowCallbackSecretProvider secretProvider,
        TimeProvider? timeProvider = null
    )
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _secretProvider = secretProvider;
    }

    /// <inheritdoc />
    public string GenerateToken(Guid instanceGuid, Actor actor, IEnumerable<WorkflowRequest> workflows)
    {
        AppCode appCode = _secretProvider.GetSigningSecret();

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(appCode.Code));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Claims = new Dictionary<string, object>
            {
                [JwtClaimTypes.JwtId] = instanceGuid.ToString(),
                [JwtClaimTypes.AppCode.SecretId] = appCode.Id,
                [JwtClaimTypes.WorkflowCallback.Actor] = WorkflowCallbackActorClaim.Serialize(actor),
                [JwtClaimTypes.WorkflowCallback.Commands] = CommandKeys(workflows),
            },
            // Bind the token lifetime to the signing code: the engine replays the same token on every
            // callback, so it must remain valid for as long as the code that signed it is accepted.
            IssuedAt = _timeProvider.GetUtcNow().UtcDateTime,
            Expires = appCode.ExpiresAt.UtcDateTime,
            SigningCredentials = credentials,
        };

        var handler = new JsonWebTokenHandler();
        return handler.CreateToken(tokenDescriptor);
    }

    /// <summary>
    /// The distinct app command keys across every step of <paramref name="workflows"/>, read from the
    /// command data the engine routes each callback on.
    /// </summary>
    private static IReadOnlyList<string> CommandKeys(IEnumerable<WorkflowRequest> workflows)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (WorkflowRequest workflow in workflows)
        {
            foreach (StepRequest step in workflow.Steps)
            {
                if (step.Command is not { Type: "app", Data: { } data })
                    continue;

                AppCommandData? commandData = data.Deserialize<AppCommandData>(_commandDataOptions);
                if (commandData is not null)
                    keys.Add(commandData.CommandKey);
            }
        }
        return [.. keys];
    }
}
