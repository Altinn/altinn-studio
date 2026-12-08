using System.Security.Claims;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Extensions;
using Altinn.Platform.Storage.Interface.Models;
using AltinnCore.Authentication.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace LocalTest.Tests.Storage;

public sealed class DataTypeAccessTests
{
    private const string AppOrg = "ttd";
    private const string RequiredAction = "read-sensitive";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadOrWrite_CalledByTheOrgThatOwnsTheApp_AllowsWithoutAskingThePdp(bool write)
    {
        var pdp = new Mock<IPDP>();

        Assert.True(await CanReadOrWrite(pdp, OrgPrincipal(AppOrg), AppOrg, write));
        pdp.Verify(
            service => service.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    public static TheoryData<bool, string, string?> Others() =>
        new()
        {
            { false, "other-org", AppOrg },
            { true, "other-org", AppOrg },
            { false, "user", AppOrg },
            { true, "user", AppOrg },
            { false, AppOrg, null },
            { true, AppOrg, null },
        };

    [Theory]
    [MemberData(nameof(Others))]
    public async Task ReadOrWrite_CalledByAnotherOrgOrAUser_AsksThePdpForTheAction(
        bool write,
        string caller,
        string? instanceOrg
    )
    {
        var pdp = new Mock<IPDP>();
        pdp.Setup(service =>
                service.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(new XacmlJsonResponse());
        var principal = caller == "user" ? UserPrincipal() : OrgPrincipal(caller);

        Assert.False(await CanReadOrWrite(pdp, principal, instanceOrg, write));
        pdp.Verify(
            service => service.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    private static Task<bool> CanReadOrWrite(Mock<IPDP> pdp, ClaimsPrincipal user, string? instanceOrg, bool write)
    {
        var authorization = new AuthorizationService(
            pdp.Object,
            new ClaimsPrincipalProvider(new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = user } }),
            NullLogger<AuthorizationService>.Instance
        );
        var dataType = new DataType
        {
            Id = "sensitive",
            ActionRequiredToRead = RequiredAction,
            ActionRequiredToWrite = RequiredAction,
        };
        var instance = new Instance
        {
            Id = $"1337/{Guid.NewGuid()}",
            Org = instanceOrg,
            AppId = $"{AppOrg}/app",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = "Task_1" } },
        };
        return write
            ? dataType.CanWrite(authorization, instance, CancellationToken.None)
            : dataType.CanRead(authorization, instance, CancellationToken.None);
    }

    private static ClaimsPrincipal OrgPrincipal(string org) =>
        new(new ClaimsIdentity([new Claim(AltinnCoreClaimTypes.Org, org)], "test"));

    private static ClaimsPrincipal UserPrincipal() =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(AltinnCoreClaimTypes.UserId, "1337"),
                    new Claim(AltinnCoreClaimTypes.PartyID, "1337"),
                    new Claim(AltinnCoreClaimTypes.AuthenticationLevel, "2"),
                ],
                "test"
            )
        );
}
