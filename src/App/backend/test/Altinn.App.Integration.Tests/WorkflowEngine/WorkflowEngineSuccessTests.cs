using System.Net;
using Altinn.App.Api.Models;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.WorkflowEngine;

[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public class WorkflowEngineSuccessTests(ITestOutputHelper output)
{
    /// <summary>
    /// Production leaves the data models out of the callback state, and other environments carry them by default.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessNext_ServiceTaskSuccess_AdvancesToEnd(bool cacheFormData)
    {
        await using var fixture = await AppFixture.Create(
            output,
            TestApps.Basic,
            scenario: "workflow-engine-success",
            environmentVariables: WorkflowEngineTestCollection.CacheFormData(cacheFormData)
        );

        string token = await fixture.Auth.GetUserToken(userId: 1337);

        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var readInstantiationResponse = await instantiationResponse.Read<Instance>();
        Instance instance = readInstantiationResponse.Data.Model!;

        Guid dataElementId = Guid.Parse(instance.Data.Single(d => d.DataType == "model").Id);
        using var patchResponse = await fixture.Instances.PatchFormData(
            token,
            readInstantiationResponse,
            new DataPatchRequestMultiple
            {
                Patches =
                [
                    new(
                        dataElementId,
                        JsonPatchOperation.ParseList(
                            """
                            [
                                { "op": "replace", "path": "/property1", "value": "2" },
                                { "op": "replace", "path": "/property2", "value": "2" }
                            ]
                            """
                        )
                    ),
                ],
                IgnoredValidators = null,
            }
        );
        using var readPatchResponse = await patchResponse.Read<DataPatchResponseMultiple>();
        Assert.Equal(HttpStatusCode.OK, readPatchResponse.Response.StatusCode);

        using var firstProcessNextResponse = await fixture.Instances.ProcessNext(token, readInstantiationResponse);
        using var firstProcessState = await firstProcessNextResponse.Read<AppProcessState>();

        Assert.Equal(HttpStatusCode.OK, firstProcessState.Response.StatusCode);
        Assert.Null(firstProcessState.Data.Model!.CurrentTask);
        Assert.Equal("EndEvent_1", firstProcessState.Data.Model.EndEvent);

        using var completedInstanceResponse = await fixture.Instances.Get(token, readInstantiationResponse);
        using var completedInstance = await completedInstanceResponse.Read<Instance>();
        Assert.Null(completedInstance.Data.Model!.Process.CurrentTask);
        Assert.Equal("EndEvent_1", completedInstance.Data.Model.Process.EndEvent);
        Assert.Equal(
            Altinn.Platform.Storage.Interface.Enums.ProcessStatus.Idle,
            completedInstance.Data.Model.Process.Status
        );
    }
}
