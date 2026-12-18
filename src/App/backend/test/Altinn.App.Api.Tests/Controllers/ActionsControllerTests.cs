using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Altinn.App.Api.Controllers;
using Altinn.App.Api.Models;
using Altinn.App.Api.Tests.Data;
using Altinn.App.Api.Tests.Data.apps.tdd.task_action.config.models;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.App.Core.Models.UserAction;
using Altinn.App.Core.Models.Validation;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class ActionsControllerTests : ApiTestBase
{
    private static readonly JsonSerializerOptions _jsonSerializerOptions = new JsonSerializerOptions(
        JsonSerializerDefaults.Web
    );
    private readonly ITestOutputHelper _outputHelper;

    public ActionsControllerTests(ITestOutputHelper outputHelper)
        : base(outputHelper)
    {
        _outputHelper = outputHelper;
    }

    [Fact]
    public async Task Perform_returns_403_if_user_not_authorized()
    {
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        await TestData.SetProcessStatus(org, app, 1337, guid, ProcessStatus.Processing);
        string token = TestAuthentication.GetUserToken(1000, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent(
            "{\"action\":\"lookup_unauthorized\"}",
            Encoding.UTF8,
            "application/json"
        );
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        // Verify that [ResponseCache] attribute is being set by filter
        Assert.NotNull(response.Headers.CacheControl);
        Assert.Equal("no-store, no-cache", response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Perform_returns_401_if_user_not_authenticated()
    {
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        using var content = new StringContent(
            "{\"action\":\"lookup_unauthorized\"}",
            Encoding.UTF8,
            "application/json"
        );
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Perform_returns_401_if_userId_is_null()
    {
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        using var content = new StringContent(
            "{\"action\":\"lookup_unauthorized\"}",
            Encoding.UTF8,
            "application/json"
        );
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Perform_returns_400_if_action_is_null()
    {
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(1000, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent("{\"action\":null}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Perform_returns_409_if_process_not_started()
    {
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef43");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent("{\"action\":\"lookup\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Perform_returns_409_if_process_ended()
    {
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef42");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(1000, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent("{\"action\":\"lookup\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData(ProcessStatus.Processing)]
    public async Task Perform_WhenProcessStatusBlocks_ReturnsSharedProblemBeforeAction(ProcessStatus processStatus)
    {
        OverrideServicesForThisTest = services => services.AddTransient<IUserAction, LookupAction>();
        const string org = "tdd";
        const string app = "task-action";
        var guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        await TestData.SetProcessStatus(org, app, 1337, guid, processStatus);
        try
        {
            HttpClient client = GetRootedClient(org, app);
            string token = TestAuthentication.GetUserToken(1000, authenticationLevel: 3);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                AuthorizationSchemes.Bearer,
                token
            );
            using JsonContent content = JsonContent.Create(new { action = "lookup" });

            using HttpResponseMessage response = await client.PostAsync(
                $"/{org}/{app}/instances/1337/{guid}/actions",
                content
            );

            await ProcessStatusProblemAssertions.AssertResponse(response, processStatus);
        }
        finally
        {
            TestData.DeleteInstanceAndData(org, app, 1337, guid);
        }
    }

    [Fact]
    public async Task Perform_returns_200_if_action_succeeded()
    {
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, LookupAction>();
        };
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(1000, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var requestContent = new StringContent("{\"action\":\"lookup\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            requestContent
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        var expectedString = """
            {
              "instance": {},
              "updatedDataModels": {},
              "updatedValidationIssues": {},
              "clientActions": [
                {
                  "id": "nextPage",
                  "metadata": null
                }
              ],
              "error": null
            }
            """;
        CompareResult<UserActionResponse>(
            expectedString,
            content,
            mutator: actionResponse =>
            {
                // Don't compare the instance object
                if (actionResponse != null)
                {
                    actionResponse.Instance = new();
                }
            }
        );
    }

    [Fact]
    public async Task Perform_returns_400_if_action_failed_and_errorType_is_BadRequest()
    {
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, LookupAction>();
        };
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(400, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent("{\"action\":\"lookup\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Perform_returns_401_if_action_failed_and_errorType_is_Unauthorized()
    {
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, LookupAction>();
        };
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(userId: 401, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent("{\"action\":\"lookup\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Perform_returns_409_if_action_failed_and_errorType_is_Conflict()
    {
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, LookupAction>();
        };
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(userId: 409, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent("{\"action\":\"lookup\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Perform_returns_500_if_action_failed_and_errorType_is_Internal()
    {
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, LookupAction>();
        };
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(userId: 500, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent("{\"action\":\"lookup\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task Perform_returns_404_if_action_implementation_not_found()
    {
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, LookupAction>();
        };
        var org = "tdd";
        var app = "task-action";
        HttpClient client = GetRootedClient(org, app);
        Guid guid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        TestData.PrepareInstance(org, app, 1337, guid);
        string token = TestAuthentication.GetUserToken(userId: 1001, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        using var content = new StringContent("{\"action\":\"notfound\"}", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"/{org}/{app}/instances/1337/{guid}/actions",
            content
        );
        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, 1337, guid);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PerformFillActionThatMutatesData()
    {
        var org = "tdd";
        var app = "task-action";
        Guid instanceGuid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        int instanceOwner = 1337;
        TestData.PrepareInstance(org, app, 1337, instanceGuid);
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, FillAction>();
        };
        var client = GetRootedUserClient(org, app, 1337);
        string token = TestAuthentication.GetUserToken(userId: 1001, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Run buttonId "add"
        using var content = JsonContent.Create(new { action = "fill", buttonId = "add" });
        using HttpResponseMessage addResponse = await client.PostAsync(
            $"/{org}/{app}/instances/{instanceOwner}/{instanceGuid}/actions",
            content
        );

        var parsedAddResponse = await VerifyStatusAndDeserialize<UserActionResponse>(addResponse, HttpStatusCode.OK);
        Assert.Empty(parsedAddResponse.ClientActions!);
        Assert.NotNull(parsedAddResponse.Instance);
        Assert.Equal($"{instanceOwner}/{instanceGuid}", parsedAddResponse.Instance.Id);
        var dataElement = Assert.Single(parsedAddResponse.Instance.Data);

        Assert.Single(parsedAddResponse.UpdatedDataModels!);
        var schemeElement = Assert.IsType<JsonElement>(
            Assert.Contains(dataElement.Id, parsedAddResponse.UpdatedDataModels!)
        );
        var scheme =
            schemeElement.Deserialize<Scheme>(_jsonSerializerOptions)
            ?? throw new Exception("Failed to deserialize Scheme");
        Assert.Equal("Hello a", scheme.TestCustomButtonInput);

        // Run buttonId "update"
        using var updateContent = JsonContent.Create(new { action = "fill", buttonId = "update" });
        using HttpResponseMessage updateResponse = await client.PostAsync(
            $"/{org}/{app}/instances/{instanceOwner}/{instanceGuid}/actions",
            updateContent
        );
        var parsedUpdateResponse = await VerifyStatusAndDeserialize<UserActionResponse>(
            updateResponse,
            HttpStatusCode.OK
        );
        Assert.Empty(parsedUpdateResponse.ClientActions!);
        Assert.NotNull(parsedUpdateResponse.Instance);
        Assert.Equal($"{instanceOwner}/{instanceGuid}", parsedUpdateResponse.Instance.Id);
        var updatedDataElement = Assert.Single(parsedUpdateResponse.Instance.Data);
        Assert.Single(parsedUpdateResponse.UpdatedDataModels!);
        var updatedSchemeElement = Assert.IsType<JsonElement>(
            Assert.Contains(updatedDataElement.Id, parsedUpdateResponse.UpdatedDataModels!)
        );
        var updatedScheme =
            updatedSchemeElement.Deserialize<Scheme>(_jsonSerializerOptions)
            ?? throw new Exception("Failed to deserialize Scheme");
        Assert.Equal("Hello a", updatedScheme.TestCustomButtonInput);
        Assert.Equal("Her kommer det data fra backend", updatedScheme.TestCustomButtonReadOnlyInput);

        Assert.Contains(
            "Her kommer det data fra backend",
            TestData.GetDataElementBlobContnet(org, app, instanceOwner, instanceGuid, Guid.Parse(updatedDataElement.Id))
        );

        // Run buttonId "replace"
        using var replaceContent = JsonContent.Create(new { action = "fill", buttonId = "replace" });
        using HttpResponseMessage replaceResponse = await client.PostAsync(
            $"/{org}/{app}/instances/{instanceOwner}/{instanceGuid}/actions",
            replaceContent
        );
        var parsedReplaceResponse = await VerifyStatusAndDeserialize<UserActionResponse>(
            replaceResponse,
            HttpStatusCode.OK
        );
        Assert.Empty(parsedReplaceResponse.ClientActions!);
        Assert.NotNull(parsedReplaceResponse.Instance);
        Assert.Equal($"{instanceOwner}/{instanceGuid}", parsedReplaceResponse.Instance.Id);
        var replacedDataElement = Assert.Single(parsedReplaceResponse.Instance.Data);
        Assert.Single(parsedReplaceResponse.UpdatedDataModels!);
        var replacedSchemeElement = Assert.IsType<JsonElement>(
            Assert.Contains(replacedDataElement.Id, parsedReplaceResponse.UpdatedDataModels!)
        );
        var replacedScheme =
            replacedSchemeElement.Deserialize<Scheme>(_jsonSerializerOptions)
            ?? throw new Exception("Failed to deserialize Scheme");
        Assert.Equal("Replaced data", replacedScheme.description);

        Assert.Contains(
            "Replaced data",
            TestData.GetDataElementBlobContnet(org, app, instanceOwner, instanceGuid, Guid.Parse(updatedDataElement.Id))
        );

        // Run buttonId "delete"
        using var deleteContent = JsonContent.Create(new { action = "fill", buttonId = "delete" });
        using HttpResponseMessage deleteResponse = await client.PostAsync(
            $"/{org}/{app}/instances/{instanceOwner}/{instanceGuid}/actions",
            deleteContent
        );
        var parsedDeleteResponse = await VerifyStatusAndDeserialize<UserActionResponse>(
            deleteResponse,
            HttpStatusCode.OK
        );
        Assert.Empty(parsedDeleteResponse.ClientActions!);
        Assert.NotNull(parsedDeleteResponse.Instance);
        Assert.Equal($"{instanceOwner}/{instanceGuid}", parsedDeleteResponse.Instance.Id);
        Assert.Empty(parsedDeleteResponse.Instance.Data);
        Assert.Empty(parsedDeleteResponse.UpdatedDataModels!);

        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, instanceOwner, instanceGuid);
    }

    [Fact]
    public async Task PerformFillAction_GetClientActions()
    {
        var org = "tdd";
        var app = "task-action";
        Guid instanceGuid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        int instanceOwner = 1337;
        TestData.PrepareInstance(org, app, 1337, instanceGuid);
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, FillAction>();
        };
        var client = GetRootedUserClient(org, app, 1337);
        string token = TestAuthentication.GetUserToken(userId: 1001, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // run buttonId "getClientActions"
        using var getClientActionsContent = JsonContent.Create(new { action = "fill", buttonId = "getClientActions" });
        using HttpResponseMessage getClientActionsResponse = await client.PostAsync(
            $"/{org}/{app}/instances/{instanceOwner}/{instanceGuid}/actions",
            getClientActionsContent
        );
        var parsedGetClientActionsResponse = await VerifyStatusAndDeserialize<UserActionResponse>(
            getClientActionsResponse,
            HttpStatusCode.OK
        );
        Assert.Equal("nextPage", Assert.Single(parsedGetClientActionsResponse.ClientActions!).Id);

        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, instanceOwner, instanceGuid);
    }

    [Fact]
    public async Task PerformFillAction_Fail()
    {
        var org = "tdd";
        var app = "task-action";
        Guid instanceGuid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        int instanceOwner = 1337;
        TestData.PrepareInstance(org, app, 1337, instanceGuid);
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, FillAction>();
        };
        var client = GetRootedUserClient(org, app, 1337);
        string token = TestAuthentication.GetUserToken(userId: 1001, authenticationLevel: 3);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        // Run buttonId "fail"
        using var failContent = JsonContent.Create(new { action = "fill", buttonId = "fail" });
        using HttpResponseMessage failResponse = await client.PostAsync(
            $"/{org}/{app}/instances/{instanceOwner}/{instanceGuid}/actions",
            failContent
        );
        var parsedFailResponse = await VerifyStatusAndDeserialize<UserActionResponse>(
            failResponse,
            HttpStatusCode.Conflict
        );
        Assert.Equal("nextPage", Assert.Single(parsedFailResponse.ClientActions!).Id);
        Assert.NotNull(parsedFailResponse.Error);
        Assert.Equal("machine-readable-error-code", parsedFailResponse.Error!.Code);
        Assert.Equal("Her kommer det en feilmelding", parsedFailResponse.Error!.Message);

        // Cleanup testdata
        TestData.DeleteInstanceAndData(org, app, instanceOwner, instanceGuid);
    }

    [Fact]
    public async Task Perform_returns_instance_with_app_self_links()
    {
        var org = "tdd";
        var app = "task-action";
        Guid instanceGuid = new Guid("b1135209-628e-4a6e-9efd-e4282068ef41");
        int instanceOwner = 1337;
        TestData.PrepareInstance(org, app, instanceOwner, instanceGuid);
        OverrideServicesForThisTest = (services) =>
        {
            services.AddTransient<IUserAction, FillAction>();
        };
        try
        {
            var client = GetRootedUserClient(org, app, userId: 1001, authenticationLevel: 3);
            string actionsUrl = $"/{org}/{app}/instances/{instanceOwner}/{instanceGuid}/actions";

            // The frontend replaces its instance with the one in a successful response, and the error
            // responses that return the instance should have the same self links
            using var addContent = JsonContent.Create(new { action = "fill", buttonId = "add" });
            using HttpResponseMessage addResponse = await client.PostAsync(actionsUrl, addContent);
            var parsedAddResponse = await VerifyStatusAndDeserialize<UserActionResponse>(
                addResponse,
                HttpStatusCode.OK
            );
            AssertAppSelfLinks(parsedAddResponse.Instance, org, app);

            using var failContent = JsonContent.Create(new { action = "fill", buttonId = "fail" });
            using HttpResponseMessage failResponse = await client.PostAsync(actionsUrl, failContent);
            var parsedFailResponse = await VerifyStatusAndDeserialize<UserActionResponse>(
                failResponse,
                HttpStatusCode.Conflict
            );
            AssertAppSelfLinks(parsedFailResponse.Instance, org, app);

            using var notFoundContent = JsonContent.Create(new { action = "notfound" });
            using HttpResponseMessage notFoundResponse = await client.PostAsync(actionsUrl, notFoundContent);
            var parsedNotFoundResponse = await VerifyStatusAndDeserialize<UserActionResponse>(
                notFoundResponse,
                HttpStatusCode.NotFound
            );
            AssertAppSelfLinks(parsedNotFoundResponse.Instance, org, app);
        }
        finally
        {
            TestData.DeleteInstanceAndData(org, app, instanceOwner, instanceGuid);
        }
    }

    private static void AssertAppSelfLinks(Instance instance, string org, string app)
    {
        string instanceSelfLink = $"https://localhost/{org}/{app}/instances/{instance.Id}";
        Assert.Equal(instanceSelfLink, instance.SelfLinks?.Apps);
        Assert.NotEmpty(instance.Data);
        Assert.All(
            instance.Data,
            dataElement => Assert.Equal($"{instanceSelfLink}/data/{dataElement.Id}", dataElement.SelfLinks?.Apps)
        );
    }

    //TODO: replace this assertion with a proper one once fluentassertions has a json compare feature scheduled for v7 https://github.com/fluentassertions/fluentassertions/issues/2205
    private void CompareResult<T>(string expectedString, string actualString, Action<T?>? mutator = null)
    {
        _outputHelper.WriteLine($"Expected: {expectedString}");
        _outputHelper.WriteLine($"Actual: {actualString}");
        T? expected = JsonSerializer.Deserialize<T>(expectedString, _jsonSerializerOptions);
        T? actual = JsonSerializer.Deserialize<T>(actualString, _jsonSerializerOptions);
        mutator?.Invoke(actual);
        mutator?.Invoke(expected);
        Assert.Equivalent(expected, actual, strict: true);
    }

    [Theory]
    [MemberData(nameof(PartitionValidationIssuesByDataElement))]
    public void TestPartitionCodeForCompatibility(List<ValidationSourcePair> validationIssues, string expectedJson)
    {
        var partitionedIssues = ActionsController.PartitionValidationIssuesByDataElement(validationIssues);
        var json = JsonSerializer.Serialize(partitionedIssues);
        Assert.Equal(expectedJson, json);
    }

    public static TheoryData<List<ValidationSourcePair>, string> PartitionValidationIssuesByDataElement =>
        new()
        {
            { [new ValidationSourcePair("source", new List<ValidationIssueWithSource>())], """{"":{"source":[]}}""" },
            {
                [new ValidationSourcePair("source", []), new ValidationSourcePair("source2", [])],
                """{"":{"source":[],"source2":[]}}"""
            },
            {
                [
                    new ValidationSourcePair(
                        "source",
                        [
                            new()
                            {
                                DataElementId = "123445",
                                Severity = ValidationIssueSeverity.Unspecified,
                                Code = null,
                                Description = null,
                                Source = "null",
                            },
                        ]
                    ),
                ],
                """{"123445":{"source":[{"severity":0,"dataElementId":"123445","field":null,"code":null,"description":null,"source":"null"}]}}"""
            },
            {
                [
                    new ValidationSourcePair(
                        "source",
                        [
                            new()
                            {
                                DataElementId = "123445",
                                Severity = ValidationIssueSeverity.Unspecified,
                                Code = null,
                                Description = null,
                                Source = "null",
                            },
                        ]
                    ),
                    new ValidationSourcePair(
                        "source2",
                        [
                            new()
                            {
                                DataElementId = "123445",
                                Severity = ValidationIssueSeverity.Unspecified,
                                Code = null,
                                Description = null,
                                Source = "null",
                            },
                        ]
                    ),
                ],
                """{"123445":{"source":[{"severity":0,"dataElementId":"123445","field":null,"code":null,"description":null,"source":"null"}],"source2":[{"severity":0,"dataElementId":"123445","field":null,"code":null,"description":null,"source":"null"}]}}"""
            },
            {
                [
                    new ValidationSourcePair(
                        "source",
                        [
                            new()
                            {
                                Severity = ValidationIssueSeverity.Unspecified,
                                Code = null,
                                Description = null,
                                Source = "null",
                            },
                        ]
                    ),
                    new ValidationSourcePair(
                        "source2",
                        [
                            new()
                            {
                                DataElementId = "123445",
                                Severity = ValidationIssueSeverity.Unspecified,
                                Code = null,
                                Description = null,
                                Source = "null",
                            },
                        ]
                    ),
                ],
                """{"":{"source":[{"severity":0,"dataElementId":null,"field":null,"code":null,"description":null,"source":"null"}]},"123445":{"source2":[{"severity":0,"dataElementId":"123445","field":null,"code":null,"description":null,"source":"null"}]}}"""
            },
        };
}

public class FillAction : IUserAction
{
    private readonly ILogger<FillAction> _logger;
    private readonly IDataClient _dataClient;

    public string Id => "fill";

    public FillAction(ILogger<FillAction> logger, IDataClient dataClient)
    {
        _logger = logger;
        _dataClient = dataClient;
    }

    public async Task<UserActionResult> HandleAction(UserActionContext context)
    {
        _logger.LogInformation("FillAction triggered, with button id: {buttonId}", context.ButtonId);

        switch (context.ButtonId)
        {
            case "add":
                context.DataMutator.AddFormDataElement(
                    "Scheme",
                    new Scheme()
                    {
                        TestCustomButtonReadOnlyInput = "Første runde",
                        TestCustomButtonInput = "Hello a",
                        description = "Første runde",
                    }
                );
                break;
            case "update":
                var dataType =
                    context.DataMutator.GetDataType("Scheme") ?? throw new Exception("DataType \"Scheme\" not found");
                var originalDataElement = context.DataMutator.GetDataElementsForType(dataType).First();
                var data = await context.DataMutator.GetFormData<Scheme>(originalDataElement);

                data.TestCustomButtonReadOnlyInput = "Her kommer det data fra backend";
                break;
            case "replace":
                var dataElement = context.Instance.Data.Single();
                var replacement = await _dataClient.GetFormData<Scheme>(context.Instance, dataElement);
                replacement.description = "Replaced data";
                await context.DataMutator.ReplaceFormData(new DataElementIdentifier(dataElement.Id), replacement);
                break;
            case "delete":
                var elementToDelete = context.DataMutator.GetDataElementsForType("Scheme").First();
                context.DataMutator.RemoveDataElement(elementToDelete);
                break;
            case "getClientActions":
                return UserActionResult.SuccessResult([new ClientAction() { Id = "nextPage" }]);

            case "fail":
                return UserActionResult.FailureResult(
                    new ActionError()
                    {
                        Code = "machine-readable-error-code",
                        Message = "Her kommer det en feilmelding",
                        Metadata = new Dictionary<string, string>() { { "key1", "value1" } },
                    },
                    [new ClientAction() { Id = "nextPage" }],
                    errorType: ProcessErrorType.Conflict
                );
            default:
                throw new Exception($"Button id {context.ButtonId} not supported");
        }

        return UserActionResult.SuccessResult(new List<ClientAction>());
    }
}

public class LookupAction : IUserAction
{
    public string Id => "lookup";

    public async Task<UserActionResult> HandleAction(UserActionContext context)
    {
        await Task.CompletedTask;
        if (context.UserId == 400)
        {
            return UserActionResult.FailureResult(new ActionError(), errorType: ProcessErrorType.BadRequest);
        }

        if (context.UserId == 401)
        {
            return UserActionResult.FailureResult(new ActionError(), errorType: ProcessErrorType.Unauthorized);
        }

        if (context.UserId == 409)
        {
            return UserActionResult.FailureResult(new ActionError(), errorType: ProcessErrorType.Conflict);
        }

        if (context.UserId == 500)
        {
            return UserActionResult.FailureResult(new ActionError(), errorType: ProcessErrorType.Internal);
        }
        return UserActionResult.SuccessResult(new List<ClientAction>() { ClientAction.NextPage() });
    }
}
