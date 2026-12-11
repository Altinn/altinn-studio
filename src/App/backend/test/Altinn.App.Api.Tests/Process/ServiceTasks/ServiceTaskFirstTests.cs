using System.Net;
using System.Text.Json;
using Altinn.App.Api.Tests.Controllers;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Data.apps.tdd.contributer_restriction.models;
using Altinn.App.Core.Features.Process;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Process.ServiceTasks;

/// <summary>
/// An app whose process starts with two service tasks in a row, then a data task. Instantiation runs both service
/// tasks and leaves the instance on the data task, with the prefill from the create request in its form.
/// </summary>
public class ServiceTaskFirstTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "service-task-first";
    private const int InstanceOwnerPartyId = 501337;

    private readonly RecordingServiceTask _serviceTask = new();

    public ServiceTaskFirstTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        OverrideServicesForAllTests = services => services.AddSingleton<IServiceTask>(_serviceTask);
    }

    [Fact]
    public async Task Create_RunsTheServiceTasks_AndStopsOnTheDataTask_WithThePrefill()
    {
        using HttpClient client = GetRootedClient(Org, App);
        string token = TestAuthentication.GetUserToken(userId: 1337, partyId: InstanceOwnerPartyId);

        var (instance, _) = await InstancesControllerFixture.CreateInstanceSimplified(
            Org,
            App,
            InstanceOwnerPartyId,
            client,
            token,
            prefill: new Dictionary<string, string> { ["melding.name"] = "Prefilled name" }
        );

        try
        {
            Assert.Equal(["ServiceTask_1", "ServiceTask_2"], _serviceTask.ExecutedIn);
            Assert.Equal("Task_1", instance.Process.CurrentTask?.ElementId);

            string dataElementId = Assert.Single(instance.Data, d => d.DataType == "default").Id;
            using HttpResponseMessage dataResponse = await client.GetAsync(
                $"/{Org}/{App}/instances/{instance.Id}/data/{dataElementId}"
            );
            Assert.Equal(HttpStatusCode.OK, dataResponse.StatusCode);
            Skjema? form = JsonSerializer.Deserialize<Skjema>(await dataResponse.Content.ReadAsStringAsync());
            Assert.NotNull(form);
            Assert.Equal("Prefilled name", form.Melding?.Name);
        }
        finally
        {
            TestData.DeleteInstanceAndData(Org, App, instance.Id);
        }
    }

    private sealed class RecordingServiceTask : IServiceTask
    {
        private readonly List<string> _executedIn = [];

        public IReadOnlyList<string> ExecutedIn
        {
            get
            {
                lock (_executedIn)
                {
                    return [.. _executedIn];
                }
            }
        }

        public string Type => "beforeForm";

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.Stage(Execute);

        private Task<ServiceTaskResult> Execute(StageContext context)
        {
            lock (_executedIn)
            {
                _executedIn.Add(context.InstanceDataMutator.Instance.Process.CurrentTask.ElementId);
            }

            return Task.FromResult(ServiceTaskResult.Completed());
        }
    }
}
