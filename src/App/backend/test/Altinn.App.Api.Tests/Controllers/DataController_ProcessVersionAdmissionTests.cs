using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Altinn.App.Api.Models;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Mocks;
using Altinn.App.Core.Internal.Instances;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class DataControllerProcessVersionAdmissionTests : ApiTestBase
{
    private const string Org = "ttd";
    private const string App = "process-version-admission";
    private const int InstanceOwnerPartyId = 501337;
    private static readonly Guid _instanceGuid = new("d2af1cfd-db99-45f9-9625-9dfa1223485f");
    private static readonly string _instanceId = $"{InstanceOwnerPartyId}/{_instanceGuid}";
    private static readonly Guid _dataGuid = new("ed4c42a4-a6a0-4aec-b8e9-9f5d34c445ca");

    public DataControllerProcessVersionAdmissionTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        TestData.PrepareInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
    }

    [Fact]
    public async Task PatchWithPreTransitionProcessStateVersion_AfterProcessNextToActiveTask_ReturnsPreconditionFailedBeforeMutation()
    {
        var storageMetadata = new ApiTestStorageMetadata();
        OverrideServicesForThisTest = services => services.Replace(ServiceDescriptor.Singleton(storageMetadata));
        using HttpClient client = GetRootedUserClient(Org, App);

        Instance callerInstance = await Services
            .GetRequiredService<IInstanceClient>()
            .GetInstance(
                App,
                Org,
                InstanceOwnerPartyId,
                _instanceGuid,
                authenticationMethod: null,
                CancellationToken.None
            );
        Assert.Equal("Task_1", callerInstance.Process.CurrentTask.ElementId);
        int expectedVersion = storageMetadata.GetVersions(callerInstance.Id).ProcessStateVersion!.Value;

        using HttpResponseMessage processNextResponse = await client.PutAsync(
            $"{Org}/{App}/instances/{_instanceId}/process/next",
            content: null
        );
        Assert.Equal(HttpStatusCode.OK, processNextResponse.StatusCode);
        int actualVersion = storageMetadata.GetVersions(_instanceId).ProcessStateVersion!.Value;
        Assert.True(actualVersion > expectedVersion);

        Instance activeInstance = await TestData.GetInstance(Org, App, InstanceOwnerPartyId, _instanceGuid);
        Assert.Null(activeInstance.Process.Ended);
        Assert.Equal("Task_2", activeInstance.Process.CurrentTask.ElementId);
        Assert.False(activeInstance.Status!.IsArchived);
        Assert.Null(activeInstance.Status.Archived);
        Assert.Single(activeInstance.Data, element => element.Id == _dataGuid.ToString());
        int mutationRequestCountBeforePatch = storageMetadata.AggregateMutationRequestCount;

        var patchRequest = new DataPatchRequestMultiple
        {
            ExpectedProcessStateVersion = expectedVersion,
            Patches =
            [
                new(
                    _dataGuid,
                    JsonPatchOperation.ParseList(
                        """
                        [
                            { "op": "replace", "path": "/Navn", "value": "Updated name" }
                        ]
                        """
                    )
                ),
            ],
        };
        using JsonContent patchContent = JsonContent.Create(patchRequest, options: JsonSerializerOptions);
        using HttpResponseMessage patchResponse = await client.PatchAsync(
            $"{Org}/{App}/instances/{_instanceId}/data",
            patchContent
        );
        ProblemDetails problemDetails = await VerifyStatusAndDeserialize<ProblemDetails>(
            patchResponse,
            HttpStatusCode.PreconditionFailed
        );

        Assert.Equal(StatusCodes.Status412PreconditionFailed, problemDetails.Status);
        Assert.Equal("Process state has changed", problemDetails.Title);
        Assert.Contains(expectedVersion.ToString(), problemDetails.Detail);
        Assert.Contains(actualVersion.ToString(), problemDetails.Detail);
        Assert.Equal(expectedVersion, ((JsonElement)problemDetails.Extensions["expectedVersion"]!).GetInt32());
        Assert.Equal(actualVersion, ((JsonElement)problemDetails.Extensions["actualVersion"]!).GetInt32());
        Assert.Equal("application/problem+json", patchResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal(mutationRequestCountBeforePatch, storageMetadata.AggregateMutationRequestCount);
    }
}
