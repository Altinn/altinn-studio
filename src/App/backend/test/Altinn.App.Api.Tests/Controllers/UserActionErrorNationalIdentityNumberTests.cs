using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Altinn.App.Api.Models;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.UserAction;
using Altinn.Authorization.ABAC.Xacml.JsonProfile;
using Altinn.Common.PEP.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class UserActionErrorNationalIdentityNumberTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "permissive-app";
    private const int InstanceOwnerPartyId = TestAuthentication.DefaultUserPartyId;
    private const string FullNumber = "01039012345";
    private const string MaskedNumber = "010390*****";

    private readonly List<string> _createdInstanceIds = [];

    public UserActionErrorNationalIdentityNumberTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    [Fact]
    public async Task UnknownUserAction_AnswersWithTheNumberMasked()
    {
        InstanceResponse created = await CreateInstance();
        using HttpClient client = GetClient(userAction: null);

        using HttpResponseMessage response = await client.PostAsync(
            $"/{Org}/{App}/instances/{created.Id}/actions",
            Json("""{"action": "no-such-action"}""")
        );
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains(MaskedNumber, body, StringComparison.Ordinal);
        Assert.DoesNotContain(FullNumber, body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ProcessErrorType.Conflict)]
    [InlineData(ProcessErrorType.Internal)]
    public async Task FailingUserAction_AnswersWithTheNumberMasked(ProcessErrorType errorType)
    {
        InstanceResponse created = await CreateInstance();
        using HttpClient client = GetClient(new FailingUserAction(errorType));

        using HttpResponseMessage response = await client.PostAsync(
            $"/{Org}/{App}/instances/{created.Id}/actions",
            Json($$"""{"action": "{{FailingUserAction.ActionId}}"}""")
        );
        string body = await response.Content.ReadAsStringAsync();

        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains(MaskedNumber, body, StringComparison.Ordinal);
        Assert.DoesNotContain(FullNumber, body, StringComparison.Ordinal);
    }

    public override async Task DisposeAsync()
    {
        foreach (string instanceId in _createdInstanceIds)
        {
            TestData.DeleteInstanceAndData(Org, App, instanceId);
        }

        await base.DisposeAsync();
    }

    private async Task<InstanceResponse> CreateInstance()
    {
        using HttpClient client = GetRootedClient(Org, App);
        var (instance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            Org,
            App,
            InstanceOwnerPartyId,
            client,
            TestAuthentication.GetUserToken(TestAuthentication.DefaultUserId, InstanceOwnerPartyId)
        );
        _createdInstanceIds.Add(instance.Id);
        return instance;
    }

    private HttpClient GetClient(IUserAction? userAction)
    {
        var pdp = new Mock<IPDP>();
        pdp.Setup(p => p.GetDecisionForRequest(It.IsAny<XacmlJsonRequestRoot>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new XacmlJsonResponse { Response = [new XacmlJsonResult { Decision = "Permit" }] });
        OverrideServicesForThisTest = services =>
        {
            services.RemoveAll<IPDP>();
            services.AddSingleton(pdp.Object);
            if (userAction is not null)
            {
                services.AddSingleton(userAction);
            }
        };

        HttpClient client = GetRootedClient(Org, App);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            AuthorizationSchemes.Bearer,
            TestAuthentication.GetUserToken(TestAuthentication.DefaultUserId, InstanceOwnerPartyId)
        );
        return client;
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private sealed class FailingUserAction(ProcessErrorType errorType) : IUserAction
    {
        public const string ActionId = "fail";

        public string Id => ActionId;

        public Task<UserActionResult> HandleAction(UserActionContext context) =>
            Task.FromResult(
                UserActionResult.FailureResult(
                    new ActionError { Code = "failed", Message = "The action failed" },
                    errorType: errorType
                )
            );
    }
}
