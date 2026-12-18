using System.Net;
using Altinn.App.Api.Models;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.WorkflowEngine;

[Trait("Category", "Integration")]
[Collection(WorkflowEngineTestCollection.Name)]
public class WorkflowEnginePdfTests(ITestOutputHelper output, AppFixtureClassFixture classFixture)
    : IClassFixture<AppFixtureClassFixture>
{
    [Fact]
    public async Task ProcessNext_PdfServiceTask_GeneratesPdfAndCompletesWorkflow()
    {
        await using var fixtureScope = await classFixture.Get(
            output,
            TestApps.Basic,
            scenario: "workflow-engine-pdf-service-task"
        );
        var fixture = fixtureScope.Fixture;

        string token = await fixture.Auth.GetUserToken(userId: 1337);

        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var readInstantiationResponse = await instantiationResponse.Read<Instance>();
        Assert.Equal(HttpStatusCode.Created, readInstantiationResponse.Response.StatusCode);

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

        using var processNextResponse = await fixture.Instances.ProcessNext(token, readInstantiationResponse);
        using var processState = await processNextResponse.Read<AppProcessState>();

        Assert.Equal(HttpStatusCode.OK, processState.Response.StatusCode);
        Assert.Null(processState.Data.Model!.CurrentTask);
        Assert.Equal("EndEvent_1", processState.Data.Model.EndEvent);

        using var refreshedInstanceResponse = await fixture.Instances.Get(token, readInstantiationResponse);
        using var refreshedInstance = await refreshedInstanceResponse.Read<Instance>();
        Assert.Equal(HttpStatusCode.OK, refreshedInstance.Response.StatusCode);
        Assert.Contains(refreshedInstance.Data.Model!.Data, data => data.DataType == "ref-data-as-pdf");
    }

    [Fact]
    public async Task PdfPreview_IsRenderedAsTheServiceOwnerForPdfServiceTask_AndAsTheUserForForm()
    {
        await using var fixtureScope = await classFixture.Get(
            output,
            TestApps.Basic,
            scenario: "workflow-engine-pdf-service-task"
        );
        var fixture = fixtureScope.Fixture;
        string token = await fixture.Auth.GetUserToken(userId: 1337);
        using var instantiationResponse = await fixture.Instances.PostSimplified(
            token,
            new InstantiationInstance { InstanceOwner = new InstanceOwner { PartyId = "501337" } }
        );
        using var instance = await instantiationResponse.Read<Instance>();
        Assert.Equal(HttpStatusCode.Created, instance.Response.StatusCode);

        string[] formReaders = await GetReadersDuring(
            fixture,
            async () =>
            {
                using var response = await fixture.Instances.GetPdfPreview(token, instance);
                Assert.Equal(HttpStatusCode.OK, response.Response.StatusCode);
            }
        );
        string[] pdfTaskReaders = await GetReadersDuring(
            fixture,
            async () =>
            {
                using var response = await fixture.Instances.GetPdfPreview(token, instance, "Task_Pdf");
                Assert.Equal(HttpStatusCode.OK, response.Response.StatusCode);
            }
        );

        Assert.Equal(["User 1337"], formReaders);
        Assert.Equal(["ServiceOwner ttd"], pdfTaskReaders);
    }

    /// <summary>Whom the app read the form data for while the action ran, as the scenario's data processor saw it.</summary>
    private static async Task<string[]> GetReadersDuring(AppFixture fixture, Func<Task> action)
    {
        int before = (await ReadersSoFar()).Length;
        await action();
        return (await ReadersSoFar()).Skip(before).Distinct().ToArray();

        async Task<string[]> ReadersSoFar()
        {
            const string marker = "PdfReader: ";
            string logs = await fixture.GetSnapshotAppLogs();
            return logs.Split('\n')
                .Where(line => line.Contains(marker, StringComparison.Ordinal))
                .Select(line => line[(line.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..].Trim())
                .ToArray();
        }
    }
}
