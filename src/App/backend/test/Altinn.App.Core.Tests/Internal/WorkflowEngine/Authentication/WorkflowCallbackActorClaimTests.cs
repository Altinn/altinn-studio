using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Authentication;

public class WorkflowCallbackActorClaimTests
{
    private static readonly Actor _user = new()
    {
        UserId = 1337,
        AuthenticationLevel = 2,
        NationalIdentityNumber = "01017012345",
        Language = "nb",
    };
    private static readonly Actor _systemUser = new()
    {
        SystemUserId = Guid.Parse("0b1c2d3e-4f50-4617-8293-a4b5c6d7e8f9"),
        SystemUserOwnerOrgNo = "991825827",
        SystemUserName = "Integrasjon for Tønsberg",
        AuthenticationLevel = 3,
        Language = "nn",
    };
    private static readonly Actor _serviceOwner = new()
    {
        OrgId = "ttd",
        AuthenticationLevel = 3,
        Language = "en",
    };

    public static TheoryData<Actor> ActorOfEachClientKind => [_user, _systemUser, _serviceOwner];

    [Theory]
    [MemberData(nameof(ActorOfEachClientKind))]
    public void Deserialize_ReturnsTheSerializedActor(Actor actor)
    {
        Assert.Equal(actor, WorkflowCallbackActorClaim.Deserialize(WorkflowCallbackActorClaim.Serialize(actor)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void Deserialize_RefusesAClaimThatIsNoActor(string? claimValue)
    {
        Assert.Null(WorkflowCallbackActorClaim.Deserialize(claimValue));
    }
}
