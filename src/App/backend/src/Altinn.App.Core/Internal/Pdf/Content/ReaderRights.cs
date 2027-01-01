using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// What the reader may see and do. The reader is the user, or the service owner when the PDF is made with the service
/// owner's rights or by the workflow engine.
/// </summary>
internal sealed class ReaderRights(
    Instance instance,
    IAppMetadata metadata,
    IProcessReader process,
    IAuthorizationService authorization,
    IAuthenticationTokenResolver tokens,
    StorageAuthenticationMethod? authenticationMethod
)
{
    private const string Rights = "What the reader may see and do";

    /// <summary>The actions that expressions may ask about in any task.</summary>
    private static readonly string[] _knownActions =
    [
        "read",
        "write",
        "instantiate",
        "confirm",
        "sign",
        "reject",
        "complete",
    ];

    private ClaimsPrincipal? _reader;
    private IReadOnlyDictionary<string, bool>? _permissions;
    private IReadOnlyList<DataElement>? _elements;

    /// <summary>Whether the reader may do each of the actions in the instance's current task.</summary>
    public async Task<IReadOnlyDictionary<string, bool>> GetPermissions() =>
        _permissions ??= await ServiceFailures.OrStopPdf(FindPermissions(), Rights);

    /// <summary>The instance's data elements without the ones that take a right the reader does not have.</summary>
    public async Task<IReadOnlyList<DataElement>> GetReadableElements() =>
        _elements ??= await ServiceFailures.OrStopPdf(FindReadableElements(), Rights);

    private async Task<IReadOnlyDictionary<string, bool>> FindPermissions()
    {
        Dictionary<string, bool> permissions = _knownActions.ToDictionary(action => action, _ => false);
        if (instance.Process?.CurrentTask?.ElementId is not { } taskId)
        {
            return permissions;
        }

        // The app asks only about the actions of the task, so the others are not allowed whatever the policy says
        IEnumerable<AltinnAction> actions = process.GetAltinnTaskExtension(taskId)?.AltinnActions ?? [];
        List<UserAction> decisions = await authorization.AuthorizeActions(
            instance,
            await GetReader(),
            [
                .. new AltinnAction[] { new("read"), new("write") }
                    .Concat(actions)
                    .DistinctBy(action => action.Value),
            ]
        );
        // As in the app, expressions do not know about server actions
        foreach (UserAction decision in decisions.Where(decision => decision.ActionType == ActionType.ProcessAction))
        {
            permissions[decision.Id] = decision.Authorized;
        }

        return permissions;
    }

    private async Task<IReadOnlyList<DataElement>> FindReadableElements()
    {
        Dictionary<string, string> requiredActions = metadata
            .ApplicationMetadata.DataTypes.Where(type => !string.IsNullOrWhiteSpace(type.ActionRequiredToRead))
            .ToDictionary(type => type.Id, type => type.ActionRequiredToRead);
        List<string> actions =
        [
            .. instance
                .Data.Select(element => requiredActions.GetValueOrDefault(element.DataType))
                .OfType<string>()
                .Distinct(),
        ];
        if (actions.Count == 0)
        {
            return instance.Data;
        }

        // Only AuthorizeAction asks the app's own authorizers too, but it also says no when Altinn Authorization does not
        // answer. AuthorizeActions throws then.
        List<UserAction> decisions = await authorization.AuthorizeActions(
            instance,
            await GetReader(),
            [.. actions.Select(action => new AltinnAction(action))]
        );
        HashSet<string> allowed = [];
        foreach (UserAction decision in decisions.Where(decision => decision.Authorized))
        {
            if (
                await authorization.AuthorizeAction(
                    new AppIdentifier(instance),
                    new InstanceIdentifier(instance),
                    await GetReader(),
                    decision.Id
                )
            )
            {
                allowed.Add(decision.Id);
            }
        }

        return instance.Data.FindAll(element =>
            !requiredActions.TryGetValue(element.DataType, out string? action) || allowed.Contains(action)
        );
    }

    /// <summary>
    /// The one whose token the data is read with, as in the browser. The request does not say who it is: when the workflow
    /// engine makes it, its caller is the engine, which no policy has rules for.
    /// </summary>
    private async Task<ClaimsPrincipal> GetReader()
    {
        if (_reader is null)
        {
            JwtToken token = await tokens.GetAccessToken(
                authenticationMethod ?? StorageAuthenticationMethod.CurrentUser()
            );
            _reader = new ClaimsPrincipal(new ClaimsIdentity(new JwtSecurityTokenHandler().ReadJwtToken(token).Claims));
        }

        return _reader;
    }
}
