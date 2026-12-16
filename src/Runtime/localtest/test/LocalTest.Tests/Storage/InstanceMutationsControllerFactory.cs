using System.Globalization;
using System.Security.Claims;
using System.Text;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Clients;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Controllers;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.Services;
using AltinnCore.Authentication.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Moq;
using Newtonsoft.Json;

namespace LocalTest.Tests.Storage;

internal static class InstanceMutationsControllerFactory
{
    internal const string AppOrg = "ttd";

    internal static InstanceMutationsController CreateController(
        LocalStorageFixture storage,
        IAuthorization authorization,
        InstanceMutationRequest request,
        Dictionary<string, string>? headers = null,
        IInstanceMutationRepository? mutationRepository = null,
        string? org = null,
        IAuthorizationService? policyAuthorizationService = null,
        Application? application = null
    )
    {
        var applicationRepository = new Mock<IApplicationRepository>();
        applicationRepository
            .Setup(repository =>
                repository.FindOne(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                application ?? new Application { Id = "ttd/localtest-content-etag-tests", Org = "ttd" }
            );
        IOptions<GeneralSettings> settings = Options.Create(
            new GeneralSettings { Hostname = "localhost" }
        );

        byte[] body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(request));
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    org is null
                        ? [new Claim(AltinnCoreClaimTypes.UserId, "1337")]
                        :
                        [
                            new Claim(AltinnCoreClaimTypes.Org, org),
                            new Claim(AltinnCoreClaimTypes.OrgNumber, "991825827"),
                        ],
                    "test"
                )
            ),
        };
        httpContext.Request.ContentType = "application/json";
        httpContext.Request.Body = new MemoryStream(body);
        foreach ((string name, string value) in headers ?? [])
        {
            httpContext.Request.Headers[name] = value;
        }

        return new InstanceMutationsController(
            storage.DataRepository,
            Mock.Of<IBlobRepository>(),
            storage.InstanceRepository,
            mutationRepository ?? storage.MutationRepository,
            applicationRepository.Object,
            Mock.Of<IDataService>(),
            new InstanceEventService(
                storage.InstanceEventRepository,
                new HttpContextAccessor { HttpContext = httpContext }
            ),
            settings,
            authorization,
            policyAuthorizationService ?? Mock.Of<IAuthorizationService>(),
            new ProcessAuthorizer(
                authorization,
                Mock.Of<IClaimsPrincipalProvider>(provider =>
                    provider.GetUser() == httpContext.User
                ),
                settings
            )
        )
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };
    }

    internal static async Task<ActionResult<InstanceMutationResponse>> Commit(
        LocalStorageFixture storage,
        Instance instance,
        InstanceMutationRequest request,
        Dictionary<string, string> headers,
        string? org = AppOrg
    ) => (await CommitWithResponse(storage, instance, request, headers, org)).Result;

    internal static async Task<(
        ActionResult<InstanceMutationResponse> Result,
        HttpResponse Response
    )> CommitWithResponse(
        LocalStorageFixture storage,
        Instance instance,
        InstanceMutationRequest request,
        Dictionary<string, string> headers,
        string? org = AppOrg
    )
    {
        InstanceMutationsController controller = CreateController(
            storage,
            new Mock<IAuthorization>(MockBehavior.Strict).Object,
            request,
            new Dictionary<string, string>(headers),
            org: org
        );
        ActionResult<InstanceMutationResponse> result = await controller.CommitMutation(
            501337,
            InstanceGuid(instance),
            CancellationToken.None
        );
        return (result, controller.Response);
    }

    internal static async Task<Dictionary<string, string>> IdempotencyHeaders(
        LocalStorageFixture storage,
        Instance instance,
        Guid idempotencyKey
    ) =>
        new()
        {
            [StorageHeaders.IdempotencyKey] = idempotencyKey.ToString(),
            [StorageHeaders.IfInstanceVersionMatch] = (
                await ReadVersions(storage, instance)
            ).InstanceVersion.ToString(CultureInfo.InvariantCulture),
        };

    internal static Task<InstanceVersionResult> ReadVersions(
        LocalStorageFixture storage,
        Instance instance
    ) => storage.InstanceRepository.ReadVersions(InstanceGuid(instance), CancellationToken.None);

    internal static ProcessStateUpdate MoveToTask(string taskId) =>
        new()
        {
            State = new ProcessState
            {
                Started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = taskId,
                    AltinnTaskType = "data",
                    Flow = 2,
                },
            },
        };

    internal static Guid InstanceGuid(Instance instance) => Guid.Parse(instance.Id.Split('/')[1]);
}
