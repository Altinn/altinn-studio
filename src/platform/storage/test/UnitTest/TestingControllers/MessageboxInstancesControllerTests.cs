#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Common.AccessToken.Services;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Clients;
using Altinn.Platform.Storage.Configuration;
using Altinn.Platform.Storage.Controllers;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using Altinn.Platform.Storage.Services;
using Altinn.Platform.Storage.UnitTest.Extensions;
using Altinn.Platform.Storage.UnitTest.Fixture;
using Altinn.Platform.Storage.UnitTest.Mocks;
using Altinn.Platform.Storage.UnitTest.Mocks.Authentication;
using Altinn.Platform.Storage.UnitTest.Mocks.Repository;
using Altinn.Platform.Storage.UnitTest.Utils;
using Altinn.Platform.Storage.Wrappers;
using AltinnCore.Authentication.JwtCookie;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Newtonsoft.Json;
using Xunit;

namespace Altinn.Platform.Storage.UnitTest.TestingControllers;

/// <summary>
/// Initializes a new instance of the <see cref="MessageBoxInstancesControllerTests"/> class with the given <see cref="WebApplicationFactory{TStartup}"/>.
/// </summary>
public class MessageBoxInstancesControllerTests : IAsyncLifetime
{
    public enum GuardedMessageBoxUpdateRoute
    {
        Undelete,
        Delete,
    }

    private readonly TestApplicationFactory<MessageBoxInstancesController> _factory = new();

    private const string BasePath = "/storage/api/v1";

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _factory.DisposeAsync().AsTask();

    /// <summary>
    /// Scenario:
    ///   Request an existing instance.
    /// Expected:
    ///  A converted instance is returned.
    /// Success:
    ///  The instance has the expected properties.
    /// </summary>
    [Fact]
    public async Task GetMessageBoxInstance_RequestsExistingInstance_InstanceIsSuccessfullyMappedAndReturned()
    {
        // Arrange
        string instanceId = "1337/6323a337-26e7-4d40-89e8-f5bb3d80be3a";
        string expectedTitle = "Name change, Sophie Salt";
        string expectedSubstatusLabel = "Application approved";

        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage responseMessage = await client.GetAsync(
            $"{BasePath}/sbl/instances/{instanceId}?language=en"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);

        string responseContent = await responseMessage.Content.ReadAsStringAsync();
        const string expectedJson =
            "{\"id\":\"6323a337-26e7-4d40-89e8-f5bb3d80be3a\",\"instanceOwnerId\":\"1337\",\"org\":\"tdd\",\"appName\":\"endring-av-navn\",\"title\":\"Name change, Sophie Salt\",\"processCurrentTask\":\"Feedback\",\"createdDateTime\":\"2020-04-29T13:53:02.2836971Z\",\"lastChangedBy\":\"1337\",\"dueDateTime\":null,\"deleteStatus\":0,\"readStatus\":\"Unread\",\"substatus\":{\"label\":\"Application approved\",\"description\":\"Application approved by all instances.\"},\"allowDelete\":true,\"allowNewCopy\":false,\"authorizedForWrite\":true,\"authorizedForSign\":false,\"archivedDateTime\":null,\"deletedDateTime\":null,\"presentationText\":\"Sophie Salt\",\"dataValues\":null}";
        Assert.Equal(expectedJson, responseContent);
        MessageBoxInstance actual = JsonConvert.DeserializeObject<MessageBoxInstance>(
            responseContent
        );

        Assert.Equal(expectedTitle, actual.Title);
        Assert.True(actual.AllowDelete);
        Assert.True(actual.AuthorizedForWrite);
        Assert.Equal(expectedSubstatusLabel, actual.Substatus.Label);
    }

    /// <summary>
    /// Scenario:
    ///   Request an existing instance.
    /// Expected:
    ///  A converted instance is returned.
    /// Success:
    ///  The instance does not have allowed to delete permissions.
    /// </summary>
    [Fact]
    public async Task GetMessageBoxInstance_RequestsExistingInstanceUserCannotDelete_InstanceIsSuccessfullyMappedAndReturned()
    {
        // Arrange
        string instanceId = "1606/6323a337-26e7-4d40-89e8-f5bb3d80be3b";

        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        // Act
        HttpResponseMessage responseMessage = await client.GetAsync(
            $"{BasePath}/sbl/instances/{instanceId}?language=en"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);

        string responseContent = await responseMessage.Content.ReadAsStringAsync();
        MessageBoxInstance actual = JsonConvert.DeserializeObject<MessageBoxInstance>(
            responseContent
        );

        Assert.False(actual.AllowDelete);
        Assert.True(actual.AuthorizedForWrite);
    }

    /// <summary>
    /// Scenario:
    ///   Request an instance the user is not authorized to see
    /// Expected:
    ///   Authorization stops the request
    /// Success:
    ///   Forbidden response.
    /// </summary>
    [Fact]
    public async Task GetMessageBoxInstance_RequestsInstanceUserIsNotAuthorized_ForbiddenReturned()
    {
        // Arrange
        string instanceId = "1337/6323a337-26e7-4d40-89e8-f5bb3d80be3a";

        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(1, 1606, 3)
        );

        // Act
        HttpResponseMessage responseMessage = await client.GetAsync(
            $"{BasePath}/sbl/instances/{instanceId}?language=en"
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, responseMessage.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   Get an instance that does not exist.
    /// Expected result:
    ///   The instance_not_found problem.
    /// </summary>
    [Fact]
    public async Task GetMessageBoxInstance_RequestsNonExistentInstance_ReturnsInstanceNotFoundProblem()
    {
        // Arrange
        Guid instanceGuid = Guid.NewGuid();
        string instanceId = $"1337/{instanceGuid}";

        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.GetAsync(
            $"{BasePath}/sbl/instances/{instanceId}?language=en"
        );

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal("instance_not_found", problem.Type);
        Assert.Equal($"Could not find instance {instanceGuid}", problem.Detail);
    }

    [Fact]
    public async Task GetMessageBoxInstance_ArchivedInstanceCanBeCopied_UserHaveRights_InstanceIsSuccessfullyMappedAndReturned()
    {
        // Arrange
        string instanceId = "1337/07274f48-8313-4e2d-9788-bbdacef5a54e";

        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage responseMessage = await client.GetAsync(
            $"{BasePath}/sbl/instances/{instanceId}?language=en"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);

        string responseContent = await responseMessage.Content.ReadAsStringAsync();
        MessageBoxInstance actual = JsonConvert.DeserializeObject<MessageBoxInstance>(
            responseContent
        );

        Assert.True(actual.AllowNewCopy);
    }

    /// <summary>
    /// Scenario:
    ///   Restore a soft deleted instance in storage.
    /// Expected result:
    ///   The instance is restored.
    /// Success criteria:
    ///   True is returned for the http request.
    /// </summary>
    [Fact]
    public async Task Undelete_RestoreSoftDeletedInstance_ReturnsTrue()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.PutAsync(
            $"{BasePath}/sbl/instances/{1337}/da1f620f-1764-4f98-9f03-74e5e20f10fe/undelete",
            null
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string content = await response.Content.ReadAsStringAsync();
        bool actualResult = JsonConvert.DeserializeObject<bool>(content);

        Assert.True(actualResult);
    }

    /// <summary>
    /// Scenario:
    ///   Restore a soft deleted instance in storage but user has too low authentication level.
    /// Expected result:
    ///   The instance is not restored and returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Undelete_UserHasTooLowAuthLv_ReturnsStatusForbidden()
    {
        // Arrange
        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(1337, 1337, 1);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PutAsync(
            $"{BasePath}/sbl/instances/{1337}/cd41b024-f6b8-4ca7-9080-adc9eca5f0d1/undelete",
            null
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(StatusCodes.Status403Forbidden, problem.Status);
    }

    /// <summary>
    /// Scenario:
    ///   Restore a soft deleted instance in storage but response is deny.
    /// Expected result:
    ///   The instance is not restored and returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Undelete_ResponseIsDeny_ReturnsStatusForbidden()
    {
        // Arrange
        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(-1, 1);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.PutAsync(
            $"{BasePath}/sbl/instances/{1337}/cd41b024-f6b8-4ca7-9080-adc9eca5f0d1/undelete",
            null
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(StatusCodes.Status403Forbidden, problem.Status);
    }

    /// <summary>
    /// Scenario:
    ///   Restore a hard deleted instance in storage
    /// Expected result:
    ///   It should not be possible to restore a hard deleted instance
    /// Success criteria:
    ///   Response status is NotFound and the body contains correct reason.
    /// </summary>
    [Fact]
    public async Task Undelete_AttemptToRestoreHardDeletedInstance_ReturnsNotFound()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.PutAsync(
            $"{BasePath}/sbl/instances/1337/f888c42b-8749-41d6-8048-8fc28c70beaa/undelete",
            null
        );

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal("Instance was permanently deleted and cannot be restored.", problem.Detail);
    }

    /// <summary>
    /// Scenario:
    ///   Non-existent instance to be restored
    /// Expected result:
    ///   Not found
    /// </summary>
    [Fact]
    public async Task Undelete_RestoreNonExistentInstance_ReturnsNotFound()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.PutAsync(
            $"{BasePath}/sbl/instances/1337/4be22ede-a16c-4a93-be7f-c529788d6a4c/undelete",
            null
        );

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///   Soft delete an active instance in storage.
    /// Expected result:
    ///   Instance is marked for soft delete.
    /// Success criteria:
    ///   True is returned for the http request.
    /// </summary>
    [Fact]
    public async Task Delete_SoftDeleteActiveInstance_InstanceIsMarked_EventIsCreated_ReturnsTrue()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/08274f48-8313-4e2d-9788-bbdacef5a54e?hard=false"
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string content = await response.Content.ReadAsStringAsync();
        bool actualResult = JsonConvert.DeserializeObject<bool>(content);
        Assert.True(actualResult);
    }

    /// <summary>
    /// Scenario:
    ///   Soft delete an active instance in storage but user has too low authentication level.
    /// Expected result:
    ///   Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Delete_UserHasTooLowAuthLv_ReturnsStatusForbidden()
    {
        // Arrange
        Mock<IInstanceEventRepository> instanceEventRepository =
            new Mock<IInstanceEventRepository>();
        instanceEventRepository
            .Setup(s => s.InsertInstanceEvent(It.IsAny<InstanceEvent>(), null))
            .ReturnsAsync((InstanceEvent r, object o) => r);

        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(1337, 1337, 1);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/6323a337-26e7-4d40-89e8-f5bb3d80be3a?hard=false"
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(StatusCodes.Status403Forbidden, problem.Status);
    }

    /// <summary>
    /// Scenario:
    ///   Soft delete an active instance in storage but reponse is deny.
    /// Expected result:
    ///   Returns status forbidden.
    /// </summary>
    [Fact]
    public async Task Delete_ResponseIsDeny_ReturnsStatusForbidden()
    {
        // Arrange
        HttpClient client = GetTestClient();
        string token = PrincipalUtil.GetToken(-1, 1);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/6323a337-26e7-4d40-89e8-f5bb3d80be3a?hard=false"
        );

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        ProblemDetails problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(StatusCodes.Status403Forbidden, problem.Status);
    }

    /// <summary>
    /// Scenario:
    ///   Hard delete a soft deleted instance in storage.
    /// Expected result:
    ///   Instance is marked for hard delete.
    /// Success criteria:
    ///   True is returned for the http request.
    /// </summary>
    [Fact]
    public async Task Delete_HardDeleteSoftDeleted()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/7a951b5b-ef96-4032-9273-f8d7651266f4?hard=true"
        );

        // Assert
        HttpStatusCode actualStatusCode = response.StatusCode;
        string content = await response.Content.ReadAsStringAsync();
        bool actualResult = JsonConvert.DeserializeObject<bool>(content);

        HttpStatusCode expectedStatusCode = HttpStatusCode.OK;
        bool expectedResult = true;
        Assert.Equal(expectedResult, actualResult);
        Assert.Equal(expectedStatusCode, actualStatusCode);
    }

    /// <summary>
    /// Scenario:
    ///  Delete an active instance, user has write priviliges
    /// Expected result:
    ///   Instance is marked for hard delete.
    /// Success criteria:
    ///   True is returned for the http request.
    /// </summary>
    [Fact]
    public async Task Delete_ActiveHasRole_ReturnsOk()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/d9a586ca-17ab-453d-9fc5-35eaadb3369b?hard=true"
        );
        string content = await response.Content.ReadAsStringAsync();
        bool actualResult = JsonConvert.DeserializeObject<bool>(content);

        // Assert
        Assert.True(actualResult);
    }

    /// <summary>
    /// Scenario:
    ///  Delete an active instance, user does not have priviliges
    /// Expected result:
    ///  No changes are made to the instance
    /// Success criteria:
    ///   Forbidden is returned for the http request.
    /// </summary>
    [Fact]
    public async Task Delete_ActiveMissingRole_ReturnsForbidden()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(1, 1, 3)
        );

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/e6efc10e-913b-4a81-a36a-02376f5f5678?hard=true"
        );
        HttpStatusCode actualStatusCode = response.StatusCode;

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, actualStatusCode);
    }

    /// <summary>
    /// Scenario:
    ///  Delete an archived instance, user has delete priviliges
    /// Expected result:
    ///   Instance is marked for hard delete.
    /// Success criteria:
    ///   True is returned for the http request.
    /// </summary>
    [Fact]
    public async Task Delete_ArchivedHasRole_ReturnsOk()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/3b67392f-36c6-42dc-998f-c367e771dcdd?hard=false"
        );
        HttpStatusCode actualStatusCode = response.StatusCode;
        string content = await response.Content.ReadAsStringAsync();
        bool actualResult = JsonConvert.DeserializeObject<bool>(content);

        // Assert
        Assert.True(actualResult);
        Assert.Equal(HttpStatusCode.OK, actualStatusCode);
    }

    /// <summary>
    /// Scenario:
    ///  Delete an archived instance, user does not have priviliges
    /// Expected result:
    ///  No changes are made to the instance
    /// Success criteria:
    ///   Forbidden is returned for the http request.
    /// </summary>
    [Fact]
    public async Task Delete_ArchivedMissingRole_ReturnsForbidden()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(1, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/367a5e5a-12c6-4a74-b72b-766d95f859b0?hard=false"
        );
        HttpStatusCode actualStatusCode = response.StatusCode;

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, actualStatusCode);
    }

    /// <summary>
    /// Scenario:
    /// End user system tries to soft delete an instance, but GetApplicationOrErrorAsync throws an exception
    /// Expected:
    /// No changes are made to the instance
    /// Success:
    /// Internal server error is returned
    /// </summary>
    [Fact]
    public async Task Delete_GetApplicationOrErrorAsyncThrowsException_ReturnsInternalServerError()
    {
        // Arrange
        Mock<IApplicationService> applicationService = new();
        applicationService
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync(
                (null, new ProblemDetails { Status = 500, Detail = "Something went wrong" })
            );

        HttpClient client = GetTestClient(applicationServiceMock: applicationService);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );

        // Act
        HttpResponseMessage response = await client.DeleteAsync(
            $"{BasePath}/sbl/instances/1337/367a5e5a-12c6-4a74-b72b-766d95f859b0?hard=false"
        );
        HttpStatusCode actualStatusCode = response.StatusCode;

        // Assert
        Assert.Equal(HttpStatusCode.InternalServerError, actualStatusCode);
    }

    /// <summary>
    /// Scenario:
    ///  End user system tries to soft delete an instance, but GetApplicationOrErrorAsync returns app info error
    ///  Expected:
    ///  Returns status Not Found.
    ///  Success:
    ///  Status Not Found is returned.
    ///  </summary>
    [Fact]
    public async Task Delete_EndUserSoftDeletesInstance_GetApplicationOrErrorAsyncReturnsErrorNotFound_ReturnsStatusNotFound()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "367a5e5a-12c6-4a74-b72b-766d95f859b0";

        string requestUri = $"{BasePath}/sbl/instances/{instanceOwnerId}/{instanceGuid}";

        Mock<IApplicationService> applicationService = new();
        applicationService
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync((null, InstanceProblems.ApplicationNotFound("ttd/app")));

        HttpClient client = GetTestClient(applicationServiceMock: applicationService);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Scenario:
    /// End user system tries to soft delete an instance that is prevented from being deleted by PreventInstanceDeletionForDays
    /// Expected:
    /// Returns status forbidden.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_EndUserSoftDeletesInstancePreventedFromDeletion_ReturnsStatusForbidden(
        bool hard
    )
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "3f7fcd91-114e-4da1-95b6-72115f34945c";
        string requestUri = $"{BasePath}/sbl/instances/{instanceOwnerId}/{instanceGuid}";

        if (hard)
        {
            requestUri += "?hard=true";
        }

        var archived = DateTime.Parse("2024-04-29T13:53:06.117891Z");
        int daysSinceArchived = (int)(DateTime.UtcNow - archived).TotalDays;

        Application application = new() { PreventInstanceDeletionForDays = daysSinceArchived + 10 }; // Prevent deletion for longer than the instance has been archived
        Mock<IApplicationService> applicationServiceMock = new();
        applicationServiceMock
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync((application, null));

        HttpClient client = GetTestClient(applicationServiceMock: applicationServiceMock);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);
        string responseMessage = await response.Content.ReadAsStringAsync();

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(
            "Instance cannot be deleted yet due to application restrictions.",
            responseMessage
        );
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("instance_deletion_prevented", responseMessage);
    }

    /// <summary>
    /// Scenario:
    ///  End user system tries to soft delete an instance that is prevented from being deleted by PreventInstanceDeletionForDays, but the instance is not archived
    ///  Expected:
    ///  Returns success and deleted instance
    ///  </summary>
    [Fact]
    public async Task Delete_EndUserSoftDeletesInstancePreventedFromDeletion_InstanceNotArchived_ReturnsSuccess()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "7e6cc8e2-6cd4-4ad4-9ce8-c37a767677b5";
        string requestUri = $"{BasePath}/sbl/instances/{instanceOwnerId}/{instanceGuid}";

        Application application = new() { PreventInstanceDeletionForDays = 30 };
        Mock<IApplicationService> applicationServiceMock = new();
        applicationServiceMock
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync((application, null));

        HttpClient client = GetTestClient(applicationServiceMock: applicationServiceMock);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);
        string responseJson = await response.Content.ReadAsStringAsync();

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(bool.Parse(responseJson));
    }

    /// <summary>
    /// Test case: End user system tries to hard delete an instance that is prevented from being deleted by PreventInstanceDeletionForDays, but the instance is not archived
    /// Expected: Returns success and deleted instance
    /// </summary>
    /// <summary>
    /// Scenario:
    /// End user system tries to hard delete an instance that is prevented from being deleted by PreventInstanceDeletionForDays, but the instance is not archived
    /// Expected:
    /// Returns success and deleted instance
    /// </summary>
    [Fact]
    public async Task Delete_EndUserHardDeletesInstancePreventedFromDeletion_InstanceNotArchived_ReturnsSuccess()
    {
        // Arrange
        int instanceOwnerId = 1337;
        string instanceGuid = "367a5e5a-12c6-4a74-b72b-766d95f859b0";
        string requestUri = $"{BasePath}/sbl/instances/{instanceOwnerId}/{instanceGuid}";

        requestUri += "?hard=true";

        Application application = new() { PreventInstanceDeletionForDays = 30 };
        Mock<IApplicationService> applicationServiceMock = new();
        applicationServiceMock
            .Setup(x => x.GetApplicationOrErrorAsync(It.IsAny<string>()))
            .ReturnsAsync((application, null));

        Instance instance = new()
        {
            Status = new InstanceStatus(),
            AppId = "org123/app456",
            Id = "org123/app456",
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
        };

        HttpClient client = GetTestClient(applicationServiceMock: applicationServiceMock);
        string token = PrincipalUtil.GetToken(1337, 1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Act
        HttpResponseMessage response = await client.DeleteAsync(requestUri);
        string responseJson = await response.Content.ReadAsStringAsync();

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(bool.Parse(responseJson));
    }

    /// <summary>
    /// Scenario:
    ///   Search instances for an instance owner without token
    /// Expected:
    ///  User is not able to query instances.
    /// Success:
    ///   Unauthorized is returned.
    /// </summary>
    [Fact]
    public async Task Post_Search_MissingToken_ReturnsForbidden()
    {
        // Arrange
        HttpClient client = GetTestClient();
        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1337);

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, responseMessage.StatusCode);
    }

    [Theory]
    [InlineData(false, 500)]
    [InlineData(true, 499)]
    public async Task Post_Search_RepositoryError_PreservesErrorAndCancellationStatus(
        bool cancelled,
        int expectedStatus
    )
    {
        using CancellationTokenSource cancellation = new();
        if (cancelled)
        {
            cancellation.Cancel();
        }

        Mock<IInstanceRepository> repository = new();
        repository
            .Setup(instanceRepository =>
                instanceRepository.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    cancellation.Token
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Exception = "query failed" });
        MessageBoxInstancesController controller = new(
            repository.Object,
            Mock.Of<IInstanceEventRepository>(),
            Mock.Of<ITextRepository>(),
            Mock.Of<IApplicationRepository>(),
            CreateAuthorization(repository.Object),
            Mock.Of<IApplicationService>(),
            Mock.Of<Microsoft.Extensions.Logging.ILogger<MessageBoxInstancesController>>()
        );

        ObjectResult result = Assert.IsType<ObjectResult>(
            await controller.SearchMessageBoxInstances(
                GetMessageBoxQueryModel(1337),
                cancellation.Token
            )
        );

        Assert.Equal(expectedStatus, result.StatusCode);
        Assert.Equal("query failed", result.Value);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances for a given partyId and appId
    /// Expected:
    ///  There is a match for active, archived and soft deleted instances
    /// Success:
    ///  List of instances is returned
    /// </summary>
    [Fact]
    public async Task Post_Search_FilterOnAppId_ReturnsActiveArchivedAndDeletedInstances()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1600, 3)
        );
        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1600);
        queryModel.AppId = "ttd/steffens-2020-v2";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );
        string content = await responseMessage.Content.ReadAsStringAsync();
        List<MessageBoxInstance> actualResult = JsonConvert.DeserializeObject<
            List<MessageBoxInstance>
        >(content);

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Equal(1, actualResult.Count(i => i.DeleteStatus == DeleteStatusType.SoftDeleted));
        Assert.Equal(1, actualResult.Count(i => i.ProcessCurrentTask == "FormFilling"));
        Assert.Equal(
            1,
            actualResult.Count(i =>
                i.ProcessCurrentTask == "Archived" && i.DeleteStatus == DeleteStatusType.Default
            )
        );
    }

    [Fact]
    public async Task Post_Search_DomainResults_ReturnsExactSortedLocalizedHttpJson()
    {
        Guid firstId = new("a45ea5db-6dd4-4476-b774-bdb2a09da7ea");
        Guid secondId = new("b45ea5db-6dd4-4476-b774-bdb2a09da7eb");
        InstanceInternal first = CreateMessageBoxSearchInstance(
            firstId,
            "Alpha case",
            new DateTime(2026, 7, 11, 10, 30, 0, DateTimeKind.Utc),
            "20000001"
        );
        first.DueBefore = new DateTime(2026, 8, 1, 12, 0, 0, DateTimeKind.Utc);
        first.Status.ReadStatus = ReadStatus.Read;
        first.Status.Substatus = new Altinn.Platform.Storage.Interface.Models.Substatus
        {
            Label = "substatus.accepted.label",
            Description = "substatus.accepted.description",
        };
        first.DataValues = new Dictionary<string, string> { ["case"] = "alpha" };

        InstanceInternal second = CreateMessageBoxSearchInstance(
            secondId,
            "Beta case",
            new DateTime(2026, 7, 10, 9, 15, 0, DateTimeKind.Utc),
            "20000002"
        );

        Mock<IInstanceRepository> repository = new();
        repository
            .Setup(instanceRepository =>
                instanceRepository.GetInstancesFromQuery(
                    It.Is<InstanceQueryParameters>(parameters =>
                        parameters.AppId == "tdd/endring-av-navn"
                        && parameters.InstanceOwnerPartyId == 1337
                        && parameters.Size == 5000
                        && parameters.SortBy == "desc:lastChanged"
                        && parameters.IsHardDeleted == false
                        && !parameters.IncludeDataElements
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceQueryResult { Instances = [second, first] });
        HttpClient client = GetTestClient(repository);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1337, 3)
        );
        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1337);
        queryModel.AppId = "tdd/endring-av-navn";
        queryModel.Language = "en";
        queryModel.IncludeActive = true;

        HttpResponseMessage response = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        string content = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        const string expectedJson =
            "[{\"id\":\"a45ea5db-6dd4-4476-b774-bdb2a09da7ea\",\"instanceOwnerId\":\"1337\",\"org\":\"tdd\",\"appName\":\"endring-av-navn\",\"title\":\"Name change, Alpha case\",\"processCurrentTask\":\"Feedback\",\"createdDateTime\":\"2026-07-11T10:30:00Z\",\"lastChangedBy\":\"20000001\",\"dueDateTime\":\"2026-08-01T12:00:00Z\",\"deleteStatus\":0,\"readStatus\":\"Read\",\"substatus\":{\"label\":\"Application approved\",\"description\":\"Application approved by all instances.\"},\"allowDelete\":true,\"allowNewCopy\":false,\"authorizedForWrite\":true,\"authorizedForSign\":false,\"archivedDateTime\":null,\"deletedDateTime\":null,\"presentationText\":\"Alpha case\",\"dataValues\":{\"case\":\"alpha\"}},{\"id\":\"b45ea5db-6dd4-4476-b774-bdb2a09da7eb\",\"instanceOwnerId\":\"1337\",\"org\":\"tdd\",\"appName\":\"endring-av-navn\",\"title\":\"Name change, Beta case\",\"processCurrentTask\":\"Feedback\",\"createdDateTime\":\"2026-07-10T09:15:00Z\",\"lastChangedBy\":\"20000002\",\"dueDateTime\":null,\"deleteStatus\":0,\"readStatus\":\"Unread\",\"substatus\":null,\"allowDelete\":true,\"allowNewCopy\":false,\"authorizedForWrite\":true,\"authorizedForSign\":false,\"archivedDateTime\":null,\"deletedDateTime\":null,\"presentationText\":\"Beta case\",\"dataValues\":null}]";
        Assert.Equal(expectedJson, content);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances for a given partyId and appId
    /// Expected:
    ///  There are two matches, but one is a hard deleted instance
    /// Success:
    ///  Hard deleted instances are not included in the response.
    /// </summary>
    [Fact]
    public async Task Post_Search_FilterOnAppId_HardDeletedInstancesAreExcludedFromResult()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(1, 1606, 3)
        );
        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1600);
        queryModel.AppId = "ttd/complete-test";
        queryModel.Language = "en";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        string content = await responseMessage.Content.ReadAsStringAsync();
        List<MessageBoxInstance> actualResult = JsonConvert.DeserializeObject<
            List<MessageBoxInstance>
        >(content);

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Single(actualResult);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances based on unknown search parameter
    /// Expected:
    ///  Query response contains an exception.
    /// Success:
    ///  Bad request is returned
    /// </summary>
    [Fact]
    public async Task Post_Search_FilterOnUnknownParameter_BadRequestIsReturned()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );
        MessageBoxQueryModel queryModel = new MessageBoxQueryModel();

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, responseMessage.StatusCode);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with filter to only include active.
    /// Expected:
    ///  Query parameters are mapped to parameters that instanceRepository can handle.
    /// Success:
    ///  isSoftDeleted and isArchived are set to false.
    /// </summary>
    [Fact]
    public async Task Post_Search_IncludeActive_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );
        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.IncludeActive = true;

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.NotNull(actual.SortBy);
        Assert.False(actual.IncludeDataElements);
        Assert.False(actual.IsArchived);
        Assert.False(actual.IsSoftDeleted);
        Assert.Null(actual.InstanceOwnerPartyIds);
        Assert.NotNull(actual.InstanceOwnerPartyId);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with filter to only include archived.
    /// Expected:
    ///  Query parameters are mapped to parameters that instanceRepository can handle.
    /// Success:
    ///  isSoftDeleted is set to false and isArchived is set to true.
    /// </summary>
    [Fact]
    public async Task Post_Search_IncludeArchived_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.IncludeArchived = true;

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.True(actual.IsArchived);
        Assert.False(actual.IsSoftDeleted);
        Assert.Null(actual.InstanceOwnerPartyIds);
        Assert.NotNull(actual.InstanceOwnerPartyId);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with all include filters set
    /// Expected:
    ///  Query parameters are mapped to parameters that instanceRepository can handle.
    /// Success:
    ///  No new parameters are included, and the "includeX" parameters are removed.
    /// </summary>
    [Fact]
    public async Task Post_Search_IncludeAllStates_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.IncludeArchived = true;
        queryModel.IncludeActive = true;
        queryModel.IncludeDeleted = true;

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Null(actual.InstanceOwnerPartyIds);
        Assert.NotNull(actual.InstanceOwnerPartyId);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with filter to include archived and deleted instances.
    /// Expected:
    ///  Query parameters are mapped to parameters that instanceRepository can handle.
    /// Success:
    ///  isArchivedOrSoftDeleted is set to true.
    /// </summary>
    [Fact]
    public async Task Post_Search_IncludeArchivedAndDeleted_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);

        string expectedSortBy = "desc:lastChanged";

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.IncludeArchived = true;
        queryModel.IncludeDeleted = true;

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Null(actual.InstanceOwnerPartyIds);
        Assert.NotNull(actual.InstanceOwnerPartyId);
        Assert.Equal(expectedSortBy, actual.SortBy);
        Assert.True(actual.IsArchivedOrSoftDeleted);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with filter to include active and deleted instances.
    /// Expected:
    ///  Query parameters are mapped to parameters that instanceRepository can handle.
    /// Success:
    ///  isActiveOrSoftDeleted is set to true.
    /// </summary>
    [Fact]
    public async Task Post_Search_IncludeActivedAndDeleted_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.IncludeActive = true;
        queryModel.IncludeDeleted = true;

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.True(actual.IsActiveOrSoftDeleted);
        Assert.Null(actual.InstanceOwnerPartyIds);
        Assert.NotNull(actual.InstanceOwnerPartyId);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with filter to on search string and appId.
    /// Expected:
    ///  There is no overlap between search string and provided appId.
    /// Success:
    ///  Empty list is returned.
    /// </summary>
    [Fact]
    public async Task Post_Search_SearchStringDoesNotMatchAppId_EmptyListIsReturned()
    {
        // Arrange
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((InstanceQueryResult)null);

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.AppId = "ttd/endring-av-navn";
        queryModel.SearchString = "karpeDiem";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );
        string responseContent = await responseMessage.Content.ReadAsStringAsync();
        List<MessageBoxInstance> actual = JsonConvert.DeserializeObject<List<MessageBoxInstance>>(
            responseContent
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Empty(actual);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with a search string that doesn't match any app title
    /// Expected:
    ///  appIds is empty
    /// Success:
    ///  Empty list is returned.
    /// </summary>
    [Fact]
    public async Task Post_Search_SearchStringDoesNotMatchAnyApp_NoCallToRepository()
    {
        // Arrange
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((InstanceQueryResult)null);

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.SearchString = "karpeDiem";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );
        string responseContent = await responseMessage.Content.ReadAsStringAsync();
        List<MessageBoxInstance> actual = JsonConvert.DeserializeObject<List<MessageBoxInstance>>(
            responseContent
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Empty(actual);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with search string as filter.
    /// Expected:
    ///  A matching application is found and query parameters are transformed accordingly.
    /// Success:
    ///  appId is included in query string
    /// </summary>
    [Fact]
    public async Task Post_Search_MatchFoundForSearchString_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);
        string expectedAppId = "tdd/endring-av-navn";

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.SearchString = "navn";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.NotNull(actual.AppIds);
        Assert.Equal(expectedAppId, actual.AppIds.First());
        instanceRepositoryMock.VerifyAll();
    }

    /// <summary>
    /// Scenario:
    ///  Search instances with search string as filter.
    /// Expected:
    ///  Two matching application are found and query parameters are transformed accordingly.
    /// Success:
    ///  appId is included in query string.
    /// </summary>
    [Fact]
    public async Task Post_Search_MultipleMatchesFoundForSearchString_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);
        int expectedCount = 3;

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);
        queryModel.SearchString = "TEST";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.NotNull(actual.AppIds);
        Assert.Equal(expectedCount, actual.AppIds.Length);
        instanceRepositoryMock.VerifyAll();
    }

    /// <summary>
    /// Scenario:
    ///  Search instances across parties
    /// Expected:
    ///  Both instanceOwner.partyIds are forwarded to instance repository.
    /// Success:
    ///  Instances for two parties are returned
    /// </summary>
    [Fact]
    public async Task Post_Search_MultiplePartyIds_InstancesForBothIdsReturned()
    {
        // Arrange
        int expectedCount = 3;
        int expectedDistinctInstanceOwners = 2;
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(1, 1600, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1600);
        queryModel.InstanceOwnerPartyIdList.Add(1000);
        queryModel.AppId = "ttd/complete-test";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        string content = await responseMessage.Content.ReadAsStringAsync();
        List<MessageBoxInstance> actual = JsonConvert.DeserializeObject<List<MessageBoxInstance>>(
            content
        );
        int distinctInstanceOwners = actual.Select(i => i.InstanceOwnerId).Distinct().Count();

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Equal(expectedCount, actual.Count);
        Assert.Equal(expectedDistinctInstanceOwners, distinctInstanceOwners);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances based on archive reference. No state filter included.
    /// Expected:
    ///  Query parameters are mapped to parameters that instanceRepository can handle. Excluding all active instances.
    /// Success:
    ///  isArchivedOrSoftDeleted is set to true.
    /// </summary>
    [Fact]
    public async Task Post_Search_ArchiveReferenceNoStateFilter_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(1, 1600, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1600);
        queryModel.ArchiveReference = "bdb2a09da7ea";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Null(actual.InstanceOwnerPartyIds);
        Assert.NotNull(actual.InstanceOwnerPartyId);
        Assert.True(actual.IsArchivedOrSoftDeleted);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances based on archive reference. Include active and soft deleted selected.
    /// Expected:
    ///  Query parameters are mapped to parameters that instanceRepository can handle. Excluding all active instances.
    /// Success:
    ///  isArchived is set to true. isSoftDeleted is set to false.
    /// </summary>
    [Fact]
    public async Task Post_Search_ArchiveReferenceIncludeActiveAndSoftDeleted_OriginalQuerySuccesfullyConverted()
    {
        // Arrange
        InstanceQueryParameters actual = new InstanceQueryParameters();
        Mock<IInstanceRepository> instanceRepositoryMock = new Mock<IInstanceRepository>();
        instanceRepositoryMock
            .Setup(ir =>
                ir.GetInstancesFromQuery(
                    It.IsAny<InstanceQueryParameters>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<InstanceQueryParameters, CancellationToken>(
                (query, cancellationToken) =>
                {
                    actual = query;
                }
            )
            .ReturnsAsync((InstanceQueryResult)null);

        HttpClient client = GetTestClient(instanceRepositoryMock);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(1, 1600, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1600);
        queryModel.ArchiveReference = "bdb2a09da7ea";
        queryModel.IncludeActive = true;
        queryModel.IncludeDeleted = true;

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.True(actual.IsSoftDeleted);
        Assert.Null(actual.InstanceOwnerPartyIds);
        Assert.NotNull(actual.InstanceOwnerPartyId);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances based on appId.
    /// Expected:
    ///  VisibleAfter not reached for an instance, this is removed from the response.
    /// Success:
    ///  Single instance is returned.
    /// </summary>
    [Fact]
    public async Task Post_Search_VisibleDateNotReached_InstanceRemovedFromResponse()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(3, 1606, 3)
        );

        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1606);

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search?instanceOwner.partyId=1606",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        string content = await responseMessage.Content.ReadAsStringAsync();
        List<MessageBoxInstance> actual = JsonConvert.DeserializeObject<List<MessageBoxInstance>>(
            content
        );

        // Assert
        Assert.Single(actual);
    }

    /// <summary>
    /// Scenario:
    ///  Search instances for a given partyId and appId
    /// Expected:
    ///  There is a single match on an instanced in the signing task
    /// Success:
    ///  Messagebox instance contains authorizedForSign true.
    /// </summary>
    [Fact]
    public async Task Post_Search_InstanceInSigningStage_UserAuthorizedToSign()
    {
        // Arrange
        HttpClient client = GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            PrincipalUtil.GetToken(1, 1600, 3)
        );
        MessageBoxQueryModel queryModel = GetMessageBoxQueryModel(1600);
        queryModel.AppId = "ttd/signing-app";

        // Act
        HttpResponseMessage responseMessage = await client.PostAsync(
            $"{BasePath}/sbl/instances/search",
            JsonContent.Create(queryModel, new MediaTypeHeaderValue("application/json"))
        );

        string content = await responseMessage.Content.ReadAsStringAsync();
        List<MessageBoxInstance> actualResult = JsonConvert.DeserializeObject<
            List<MessageBoxInstance>
        >(content);

        // Assert
        Assert.Equal(HttpStatusCode.OK, responseMessage.StatusCode);
        Assert.Single(actualResult);
        Assert.True(actualResult[0].AuthorizedForSign);
    }

    [Fact]
    public async Task GetMessageBoxInstanceEvents_CallerNotAuthorized_ReturnsForbiddenWithoutReadingEvents()
    {
        // Arrange
        Mock<IInstanceEventRepository> repoMock = new();
        IInstanceRepository instanceRepository = Mock.Of<IInstanceRepository>(r =>
            r.GetOne(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())
            == Task.FromResult(CreateAuthorizableInstance())
        );
        IAuthorization authorization = CreateAuthorization(instanceRepository, permitted: false);
        var sut = new MessageBoxInstancesController(
            instanceRepository,
            repoMock.Object,
            null,
            null,
            authorization,
            null,
            null
        );

        // Act
        ActionResult result = await sut.GetMessageBoxInstanceEvents(1606, Guid.NewGuid());

        // Assert
        ProblemDetails forbiddenProblem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status403Forbidden
        );
        repoMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetMessageBoxInstanceEvents_AllEventTypesIncludedInSearch()
    {
        // Arrange
        string[] expectedEventTypes =
        {
            "Created",
            "Deleted",
            "Undeleted",
            "Saved",
            "Submited",
            "SubstatusUpdated",
            "Signed",
            "SentToSign",
        };

        Mock<IInstanceEventRepository> repoMock = new();
        repoMock
            .Setup(rm =>
                rm.ListInstanceEvents(
                    It.IsAny<Guid>(),
                    It.Is<string[]>(eventTypes => !expectedEventTypes.Except(eventTypes).Any()),
                    It.IsAny<DateTime?>(),
                    It.IsAny<DateTime?>()
                )
            )
            .ReturnsAsync(new List<InstanceEvent>());

        IInstanceRepository instanceRepository = Mock.Of<IInstanceRepository>(r =>
            r.GetOne(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())
            == Task.FromResult(CreateAuthorizableInstance())
        );
        var sut = new MessageBoxInstancesController(
            instanceRepository,
            repoMock.Object,
            null,
            null,
            CreateAuthorization(instanceRepository),
            null,
            null
        );

        // Act
        await sut.GetMessageBoxInstanceEvents(1606, Guid.NewGuid());

        // Assert
        repoMock.VerifyAll();
    }

    /// <summary>
    /// If simmilar events lie in the sorted list the most recent event should be persisted.
    /// Events close in time from different users are not considered duplicates.
    /// </summary>
    [Fact]
    public async Task GetMessageBoxInstanceEvents_DuplicateEventsRemoved()
    {
        // Arrange
        var eventA = new InstanceEvent
        {
            Created = DateTime.Parse("1994-06-16T11:06:59.0851832Z"),
            EventType = "Saved",
            User = new() { UserId = 1337 },
        };

        var eventB = new InstanceEvent
        {
            Created = DateTime.Parse("1994-06-16T11:07:59.0851832Z"),
            EventType = "Saved",
            User = new() { UserId = 1337 },
        };

        var eventC = new InstanceEvent
        {
            Created = DateTime.Parse("1994-06-16T11:08:02.0851832Z"),
            EventType = "Saved",
            User = new() { UserId = 2008 },
        };

        List<InstanceEvent> eventList = new() { eventA, eventB, eventC };

        Mock<IInstanceEventRepository> repoMock = new();
        repoMock
            .Setup(rm =>
                rm.ListInstanceEvents(
                    It.IsAny<Guid>(),
                    It.IsAny<string[]>(),
                    It.IsAny<DateTime?>(),
                    It.IsAny<DateTime?>()
                )
            )
            .ReturnsAsync(eventList);

        IInstanceRepository instanceRepository = Mock.Of<IInstanceRepository>(r =>
            r.GetOne(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())
            == Task.FromResult(CreateAuthorizableInstance())
        );
        var sut = new MessageBoxInstancesController(
            instanceRepository,
            repoMock.Object,
            null,
            null,
            CreateAuthorization(instanceRepository),
            null,
            null
        );

        // Act
        var response =
            await sut.GetMessageBoxInstanceEvents(1606, Guid.NewGuid()) as OkObjectResult;
        var actual = response.Value as List<SblInstanceEvent>;

        // Assert
        Assert.Equal(2, actual.Count);
        Assert.Single(actual, e => e.User.UserId == 1337);
        Assert.Contains(actual, e =>
            e.CreatedDateTime == DateTime.Parse("1994-06-16T11:07:59.0851832Z")
        );
        repoMock.VerifyAll();
    }

    /// <summary>
    /// Scenario:
    ///  Verify that the GetMessageBoxInstanceEvents method can handle and return a large number of events correctly.
    /// </summary>
    [Fact]
    public async Task GetMessageBoxInstanceEvents_LargeNumberOfEvents_ReturnsAllEvents()
    {
        // Arrange
        var largeNumberOfEvents = Enumerable
            .Range(1, 1000)
            .Select(i => new InstanceEvent
            {
                Created = DateTime.UtcNow,
                EventType = "Event",
                User = new() { UserId = i },
            })
            .ToList();
        var repoMock = new Mock<IInstanceEventRepository>();
        repoMock
            .Setup(rm =>
                rm.ListInstanceEvents(
                    It.IsAny<Guid>(),
                    It.IsAny<string[]>(),
                    It.IsAny<DateTime?>(),
                    It.IsAny<DateTime?>()
                )
            )
            .ReturnsAsync(largeNumberOfEvents);

        IInstanceRepository instanceRepository = Mock.Of<IInstanceRepository>(r =>
            r.GetOne(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>())
            == Task.FromResult(CreateAuthorizableInstance())
        );
        var sut = new MessageBoxInstancesController(
            instanceRepository,
            repoMock.Object,
            null,
            null,
            CreateAuthorization(instanceRepository),
            null,
            null
        );

        // Act
        var response =
            await sut.GetMessageBoxInstanceEvents(1606, Guid.NewGuid()) as OkObjectResult;
        var actual = response.Value as List<SblInstanceEvent>;

        // Assert
        Assert.Equal(largeNumberOfEvents.Count, actual.Count);
    }

    [Theory]
    [InlineData(GuardedMessageBoxUpdateRoute.Undelete)]
    [InlineData(GuardedMessageBoxUpdateRoute.Delete)]
    public async Task VersionBumpingInstanceUpdate_ProcessStatusConflict_ReturnsConflictWithoutEvent(
        GuardedMessageBoxUpdateRoute route
    )
    {
        const ProcessStatus currentStatus = ProcessStatus.Processing;
        const int partyId = 1337;
        Guid instanceGuid = Guid.NewGuid();
        Instance instance = TestData.Instance_1_1.Clone();
        instance.Id = $"{partyId}/{instanceGuid}";
        instance.Status ??= new InstanceStatus();
        instance.Status.IsSoftDeleted = route == GuardedMessageBoxUpdateRoute.Undelete;
        InstanceInternal internalInstance = InstanceInternalTestFactory.Create(
            instance,
            [],
            InternalId: 42,
            versions: new StorageVersions(7, 11)
        );
        Mock<IInstanceRepository> repository = new();
        repository
            .Setup(instanceRepository =>
                instanceRepository.GetOne(instanceGuid, false, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(internalInstance);
        repository
            .Setup(instanceRepository =>
                instanceRepository.Update(
                    It.IsAny<InstanceInternal>(),
                    It.IsAny<List<string>>(),
                    null,
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new ProcessStatusConflictException(currentStatus));
        Mock<IInstanceEventRepository> instanceEventRepository = new(MockBehavior.Strict);
        Mock<IApplicationService> applicationService = new();
        applicationService
            .Setup(service => service.GetApplicationOrErrorAsync(internalInstance.AppId))
            .ReturnsAsync((new Application { Id = internalInstance.AppId }, null));
        MessageBoxInstancesController controller = new(
            repository.Object,
            instanceEventRepository.Object,
            Mock.Of<ITextRepository>(),
            Mock.Of<IApplicationRepository>(),
            CreateAuthorization(repository.Object),
            applicationService.Object,
            NullLogger<MessageBoxInstancesController>.Instance
        )
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        ActionResult result =
            route == GuardedMessageBoxUpdateRoute.Undelete
                ? await controller.Undelete(partyId, instanceGuid, CancellationToken.None)
                : await controller.Delete(
                    instanceGuid,
                    partyId,
                    hard: false,
                    CancellationToken.None
                );

        ProblemDetails problem = await ProblemAsserts.AssertProblemAsync(
            result,
            StatusCodes.Status409Conflict
        );
        Assert.Equal("process_status_conflict", problem.Type);
        Assert.Contains(
            currentStatus.ToString().ToLowerInvariant(),
            problem.Detail,
            StringComparison.Ordinal
        );
        instanceEventRepository.VerifyNoOtherCalls();
    }

    /// <summary>
    /// A single instance that Altinn Authorization could not decide on gives 503, so the caller can
    /// retry, where a list leaves such an instance out.
    /// </summary>
    [Theory]
    [InlineData(PdpMockExtensions.Indeterminate, StatusCodes.Status503ServiceUnavailable)]
    [InlineData(PdpMockExtensions.Deny, StatusCodes.Status403Forbidden)]
    public async Task GetMessageBoxInstance_NotPermitted_AnswersByWhetherAuthorizationDecided(
        string decision,
        int expectedStatus
    )
    {
        InstanceInternal instance = CreateAuthorizableInstance();
        instance.Status = new InstanceStatus();
        Mock<IInstanceRepository> instanceRepository = new();
        instanceRepository
            .Setup(r => r.GetOne(instance.Id, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(instance);
        MessageBoxInstancesController sut = new(
            instanceRepository.Object,
            Mock.Of<IInstanceEventRepository>(),
            Mock.Of<ITextRepository>(),
            Mock.Of<IApplicationRepository>(),
            AuthorizationServiceFactory.Create(
                new Mock<IPDP>().SetupDecision(decision),
                instanceRepository,
                new DefaultHttpContext { User = PrincipalUtil.GetPrincipal(1337, 1606) }
            ),
            Mock.Of<IApplicationService>(),
            NullLogger<MessageBoxInstancesController>.Instance
        );

        ActionResult result = await sut.GetMessageBoxInstance(
            1606,
            instance.Id,
            "nb",
            CancellationToken.None
        );

        await ProblemAsserts.AssertProblemAsync(result, expectedStatus);
    }

    /// <summary>
    /// The real authorization service over <paramref name="instanceRepository"/>, with a PDP that
    /// permits every action when <paramref name="permitted"/> is true and denies them otherwise.
    /// </summary>
    private static IAuthorization CreateAuthorization(
        IInstanceRepository instanceRepository,
        bool permitted = true
    ) =>
        AuthorizationServiceFactory.Create(
            new Mock<IPDP>().SetupPermit(permitted),
            instanceRepository,
            new DefaultHttpContext { User = PrincipalUtil.GetPrincipal(1337, 1606) }
        );

    private static InstanceInternal CreateAuthorizableInstance() =>
        new()
        {
            Id = Guid.NewGuid(),
            InstanceOwner = new InstanceOwner { PartyId = "1606" },
            Org = "ttd",
            AppId = "ttd/test-app",
        };

    private static MessageBoxQueryModel GetMessageBoxQueryModel(int instanceOwnerPartyId)
    {
        return new MessageBoxQueryModel
        {
            InstanceOwnerPartyIdList = new List<int> { instanceOwnerPartyId },
        };
    }

    private static InstanceInternal CreateMessageBoxSearchInstance(
        Guid id,
        string presentationText,
        DateTime created,
        string lastChangedBy
    )
    {
        return new InstanceInternal
        {
            Id = id,
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            AppId = "tdd/endring-av-navn",
            Org = "tdd",
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = "Task_1",
                    AltinnTaskType = "feedback",
                },
            },
            Status = new InstanceStatus(),
            PresentationTexts = new Dictionary<string, string> { ["Title"] = presentationText },
            Created = created,
            LastChanged = created,
            LastChangedBy = lastChangedBy,
            Data = [],
        };
    }

    private HttpClient GetTestClient(
        Mock<IInstanceRepository> instanceRepositoryMock = null,
        Mock<IApplicationService> applicationServiceMock = null,
        bool enableWolverine = false
    )
    {
        // No setup required for these services. They are not in use by the MessageBoxInstancesController
        Mock<IKeyVaultClientWrapper> keyVaultWrapper = new Mock<IKeyVaultClientWrapper>();
        Mock<IPartiesWithInstancesClient> partiesWrapper = new Mock<IPartiesWithInstancesClient>();

        HttpClient client = _factory
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.AddMockRepositories();

                    if (instanceRepositoryMock != null)
                    {
                        services.AddSingleton(instanceRepositoryMock.Object);
                    }

                    if (applicationServiceMock != null)
                    {
                        services.AddSingleton(applicationServiceMock.Object);
                    }

                    services.AddSingleton(keyVaultWrapper.Object);
                    services.AddSingleton(partiesWrapper.Object);
                    services.AddSingleton<IPDP, PepWithPDPAuthorizationMockSI>();
                    services.AddSingleton<
                        IPostConfigureOptions<JwtCookieOptions>,
                        JwtCookiePostConfigureOptionsStub
                    >();
                    services.AddSingleton<
                        IPublicSigningKeyProvider,
                        PublicSigningKeyProviderMock
                    >();
                    services.Configure<WolverineSettings>(opts =>
                    {
                        opts.EnableSending = enableWolverine;
                    });
                });
            })
            .CreateClient();

        return client;
    }
}
