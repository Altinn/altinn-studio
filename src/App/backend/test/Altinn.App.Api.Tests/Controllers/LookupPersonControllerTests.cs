using System.Net;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Api.Models;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Helpers;
using Altinn.Platform.Register.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class LookupPersonControllerTests : ApiTestBase
{
    private const string Org = "tdd";
    private const string App = "contributer-restriction";

    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnknownTypeHandling = JsonUnknownTypeHandling.JsonElement,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public LookupPersonControllerTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    [Fact]
    public async Task Post_PersonSearch_HappyPath_ReturnsOk()
    {
        HttpClient client = GetHttpClient();

        var sendAsyncCalled = false;
        SendAsync = async message =>
        {
            Assert.Equal($"/register/api/v1/persons", message.RequestUri!.PathAndQuery);
            string socialSecurityNumber = message.Headers.GetValues("X-Ai-NationalIdentityNumber").First();
            string lastName = message.Headers.GetValues("X-Ai-LastName").First();

            OutputHelper.WriteLine("Person client request headers:");
            OutputHelper.WriteLine("X-Ai-NationalIdentityNumber: " + socialSecurityNumber);
            OutputHelper.WriteLine("X-Ai-LastName: " + lastName + " (base64)");

            sendAsyncCalled = true;

            var person = new Person
            {
                SSN = "12345678901",
                Name = "Ola Normann",
                FirstName = "Ola Normann",
                MiddleName = null,
                LastName = "Normann",
            };

            string personJson = JsonSerializer.Serialize(person);
            var responseContent = new StringContent(personJson);

            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content = responseContent;

            return await Task.FromResult(response);
        };

        using var requestContent = new StringContent(
            """{"SocialSecurityNumber": "12345678901", "LastName": "Normann"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PostAsync($"{Org}/{App}/api/v1/lookup/person", requestContent);

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var personSearchResponse = JsonSerializer.Deserialize<LookupPersonResponse>(
            responseContent,
            _jsonSerializerOptions
        );

        Assert.NotNull(personSearchResponse);
        Assert.True(personSearchResponse?.Success);
        Assert.NotNull(personSearchResponse?.PersonDetails);
        Assert.Equal("12345678901", personSearchResponse?.PersonDetails?.Ssn);
        Assert.Equal("Normann", personSearchResponse?.PersonDetails?.LastName);
    }

    [Fact]
    public async Task Post_PersonSearch_NotFound_Returned_Correctly()
    {
        HttpClient client = GetHttpClient();

        var sendAsyncCalled = false;
        SendAsync = async message =>
        {
            Assert.Equal($"/register/api/v1/persons", message.RequestUri!.PathAndQuery);
            sendAsyncCalled = true;

            var response = new HttpResponseMessage(HttpStatusCode.NotFound);

            return await Task.FromResult(response);
        };

        using var requestContent = new StringContent(
            """{"SocialSecurityNumber": "12345678901", "LastName": "Normann"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PostAsync($"{Org}/{App}/api/v1/lookup/person", requestContent);

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var personSearchResponse = JsonSerializer.Deserialize<LookupPersonResponse>(
            responseContent,
            _jsonSerializerOptions
        );

        Assert.NotNull(personSearchResponse);
        Assert.False(personSearchResponse?.Success);
        Assert.Null(personSearchResponse?.PersonDetails);
    }

    [Fact]
    public async Task Post_PersonSearch_Forbidden_Returned_Correctly()
    {
        HttpClient client = GetHttpClient();

        var sendAsyncCalled = false;
        SendAsync = async message =>
        {
            Assert.Equal($"/register/api/v1/persons", message.RequestUri!.PathAndQuery);
            sendAsyncCalled = true;

            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);

            return await Task.FromResult(response);
        };

        using var requestContent = new StringContent(
            """{"SocialSecurityNumber": "12345678901", "LastName": "Normann"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PostAsync($"{Org}/{App}/api/v1/lookup/person", requestContent);

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var personSearchResponse = JsonSerializer.Deserialize<ProblemDetails>(responseContent, _jsonSerializerOptions);

        Assert.NotNull(personSearchResponse);
        Assert.Equal("Forbidden", personSearchResponse?.Title, ignoreCase: true);
        Assert.Equal("Access to the register is forbidden", personSearchResponse?.Detail, ignoreCase: true);
        Assert.Equal(StatusCodes.Status403Forbidden, personSearchResponse?.Status);
    }

    [Fact]
    public async Task Post_PersonSearch_TooManyRequests_Returned_Correctly()
    {
        HttpClient client = GetHttpClient();

        var sendAsyncCalled = false;
        SendAsync = async message =>
        {
            Assert.Equal($"/register/api/v1/persons", message.RequestUri!.PathAndQuery);
            sendAsyncCalled = true;

            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);

            return await Task.FromResult(response);
        };

        using var requestContent = new StringContent(
            """{"SocialSecurityNumber": "12345678901", "LastName": "Normann"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PostAsync($"{Org}/{App}/api/v1/lookup/person", requestContent);

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var personSearchResponse = JsonSerializer.Deserialize<ProblemDetails>(responseContent, _jsonSerializerOptions);

        Assert.NotNull(personSearchResponse);
        Assert.Equal("Too many requests", personSearchResponse?.Title, ignoreCase: true);
        Assert.Equal("Too many requests to the register", personSearchResponse?.Detail, ignoreCase: true);
        Assert.Equal(StatusCodes.Status429TooManyRequests, personSearchResponse?.Status);
    }

    [Fact]
    public async Task Post_PersonSearch_Other_PlatformException_Returned_Correctly()
    {
        HttpClient client = GetHttpClient();

        var sendAsyncCalled = false;
        SendAsync = message =>
        {
            Assert.Equal($"/register/api/v1/persons", message.RequestUri!.PathAndQuery);
            sendAsyncCalled = true;

            throw new PlatformHttpException(HttpStatusCode.InternalServerError, "Error");
        };

        using var requestContent = new StringContent(
            """{"SocialSecurityNumber": "12345678901", "LastName": "Normann"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PostAsync($"{Org}/{App}/api/v1/lookup/person", requestContent);

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var personSearchResponse = JsonSerializer.Deserialize<ProblemDetails>(responseContent, _jsonSerializerOptions);

        Assert.NotNull(personSearchResponse);
        Assert.Equal("Error when calling register", personSearchResponse?.Title, ignoreCase: true);
        Assert.Equal("Error", personSearchResponse?.Detail, ignoreCase: true);
        Assert.Equal(StatusCodes.Status500InternalServerError, personSearchResponse?.Status);
    }

    [Fact]
    public async Task Post_PersonSearch_General_Exception_Returned_Correctly()
    {
        HttpClient client = GetHttpClient();

        var sendAsyncCalled = false;
        SendAsync = message =>
        {
            Assert.Equal($"/register/api/v1/persons", message.RequestUri!.PathAndQuery);
            sendAsyncCalled = true;

            throw new Exception("General error");
        };

        using var requestContent = new StringContent(
            """{"SocialSecurityNumber": "12345678901", "LastName": "Normann"}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );

        HttpResponseMessage response = await client.PostAsync($"{Org}/{App}/api/v1/lookup/person", requestContent);

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var personSearchResponse = JsonSerializer.Deserialize<ProblemDetails>(responseContent, _jsonSerializerOptions);

        Assert.NotNull(personSearchResponse);
        Assert.Equal("Error when calling the Person Register", personSearchResponse?.Title, ignoreCase: true);
        Assert.Equal(
            "Something went wrong when calling the Person Register API.",
            personSearchResponse?.Detail,
            ignoreCase: true
        );
        Assert.Equal(StatusCodes.Status500InternalServerError, personSearchResponse?.Status);
    }

    private HttpClient GetHttpClient()
    {
        HttpClient client = GetRootedClient(Org, App);
        string token = TestAuthentication.GetUserToken(1337);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);
        return client;
    }
}
