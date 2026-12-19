using System.Net;
using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Altinn.App.Api.Models;
using Altinn.App.Core.Constants;
using Altinn.Platform.Register.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit.Abstractions;

namespace Altinn.App.Api.Tests.Controllers;

public class LookupOrganizationControllerTests : ApiTestBase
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

    public LookupOrganizationControllerTests(ITestOutputHelper outputHelper)
        : base(outputHelper) { }

    [Fact]
    public async Task Get_LookupOrganization_WithValidOrgNr_Returns_LookupOrganizationResponse()
    {
        HttpClient client = GetHttpClient();
        var orgNr = "123456789";
        var orgName = "Test Company AS";

        var sendAsyncCalled = false;
        SendAsync = async message =>
        {
            Assert.Equal($"/register/api/v1/organizations/{orgNr}", message.RequestUri!.PathAndQuery);

            OutputHelper.WriteLine("ER client query string:");
            OutputHelper.WriteLine("Path: " + message.RequestUri.PathAndQuery);

            sendAsyncCalled = true;
            var organization = new Organization
            {
                Name = orgName,
                OrgNumber = orgNr,
                BusinessAddress = "Test Street 1, 1234 Test City",
                MailingAddress = "Test Street 1, 1234 Test City",
                BusinessPostalCode = "1234",
                BusinessPostalCity = "Test City",
                EMailAddress = "test@company.no",
                FaxNumber = "12345678",
                InternetAddress = "www.company.no",
                MailingPostalCity = "Test City",
                MailingPostalCode = "1234",
                MobileNumber = "12345678",
                TelephoneNumber = "12345678",
                UnitStatus = "Active",
                UnitType = "AS",
            };

            string orgJson = JsonSerializer.Serialize(organization, _jsonSerializerOptions);
            var responseContent = new StringContent(orgJson);

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = responseContent };

            return await Task.FromResult(response);
        };

        HttpResponseMessage response = await client.GetAsync($"{Org}/{App}/api/v1/lookup/organisation/{orgNr}");

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var orgLookupResponse = JsonSerializer.Deserialize<LookupOrganizationResponse>(
            responseContent,
            _jsonSerializerOptions
        );

        Assert.NotNull(orgLookupResponse);
        Assert.True(orgLookupResponse?.Success);
        Assert.NotNull(orgLookupResponse?.OrganizationDetails);
        Assert.Equal(orgNr, orgLookupResponse?.OrganizationDetails?.OrgNr);
        Assert.Equal(orgName, orgLookupResponse?.OrganizationDetails?.Name);
    }

    [Fact]
    public async Task Get_LookupOrganization_NotFound_Returned_Correctly()
    {
        HttpClient client = GetHttpClient();

        var orgNr = "123456789";

        var sendAsyncCalled = false;
        SendAsync = async message =>
        {
            Assert.Equal($"/register/api/v1/organizations/{orgNr}", message.RequestUri!.PathAndQuery);
            sendAsyncCalled = true;
            var response = new HttpResponseMessage(HttpStatusCode.NotFound);
            return await Task.FromResult(response);
        };

        HttpResponseMessage response = await client.GetAsync($"{Org}/{App}/api/v1/lookup/organisation/{orgNr}");

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var orgLookupResponse = JsonSerializer.Deserialize<LookupOrganizationResponse>(
            responseContent,
            _jsonSerializerOptions
        );

        Assert.NotNull(orgLookupResponse);
        Assert.False(orgLookupResponse?.Success);
        Assert.Null(orgLookupResponse?.OrganizationDetails);
    }

    [Fact]
    public async Task Post_LookupOrganization_General_Exception_Returned_Correctly()
    {
        HttpClient client = GetHttpClient();
        var orgNr = "123456789";

        var sendAsyncCalled = false;
        SendAsync = message =>
        {
            Assert.Equal($"/register/api/v1/organizations/{orgNr}", message.RequestUri!.PathAndQuery);
            sendAsyncCalled = true;

            throw new Exception("General error");
        };

        HttpResponseMessage response = await client.GetAsync($"{Org}/{App}/api/v1/lookup/organisation/{orgNr}");

        Assert.True(sendAsyncCalled);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

        string responseContent = await response.Content.ReadAsStringAsync();
        OutputHelper.WriteLine(responseContent);
        var personSearchResponse = JsonSerializer.Deserialize<ProblemDetails>(responseContent, _jsonSerializerOptions);

        Assert.NotNull(personSearchResponse);
        Assert.Equal("Error when calling register", personSearchResponse?.Title, ignoreCase: true);
        Assert.Equal(
            "Something went wrong when calling the Organization Register API.",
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
