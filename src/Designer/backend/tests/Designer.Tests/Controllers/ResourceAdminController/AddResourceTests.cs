using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Designer.Tests.Controllers.ApiTests;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Moq;
using Newtonsoft.Json;
using Xunit;

namespace Designer.Tests.Controllers.ResourceAdminController;

public class AddResourceTests
    : ResourceAdminControllerTestsBaseClass<AddResourceTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    public AddResourceTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    [Fact]
    public async Task AddServiceResource_StatusCreated()
    {
        //Arrange
        string uri = $"{VersionPrefix}/ttd/resources/addresource";
        using HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Post, uri);

        ServiceResource serviceResource = new ServiceResource
        {
            Identifier = "resource1",
            Title = new Dictionary<string, string> { { "en", "resourcetest" }, { "no", "ressurstest" } },
            Description = new Dictionary<string, string>
            {
                { "en", "test of resourceadminController" },
                { "no", "test av resourceAdminController" },
            },
            RightDescription = new Dictionary<string, string>
            {
                { "en", "Access Management" },
                { "no", "Tilgangsstyring" },
            },
            Homepage = "test.no",
            Status = "Active",
            ContactPoints = null,
            IsPartOf = "Altinn",
            ThematicArea = "",
            ResourceReferences = GetTestResourceReferences(),
            Delegable = true,
            Visible = true,
            HasCompetentAuthority = new CompetentAuthority
            {
                Organization = "ttd",
                Orgcode = "test",
                Name = new Dictionary<string, string>(),
            },
            Keywords = GetTestKeywords(),
            ResourceType = ResourceType.Default,
        };

        RepositoryMock
            .Setup(r => r.AddServiceResource(It.IsAny<IResourceFiles>(), It.IsAny<ServiceResource>()))
            .ReturnsAsync(new StatusCodeResult(201));
        httpRequestMessage.Content = new StringContent(
            JsonConvert.SerializeObject(serviceResource),
            System.Text.Encoding.UTF8,
            "application/json"
        );

        //Act
        using HttpResponseMessage res = await HttpClient.SendAsync(httpRequestMessage);

        //Assert
        RepositoryMock.VerifyAll();
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    [Fact]
    public async Task AddServiceResource_WithoutAnAntiforgeryToken_IsRefused()
    {
        using HttpClient clientWithoutXsrf = CreateTestClientWithAuthHandler<TestAuthHandler>();

        using HttpRequestMessage request = new(HttpMethod.Post, $"{VersionPrefix}/ttd/resources/addresource");
        request.Content = new StringContent(
            JsonConvert.SerializeObject(new ServiceResource { Identifier = "resource1" }),
            System.Text.Encoding.UTF8,
            "application/json"
        );
        using HttpResponseMessage response = await clientWithoutXsrf.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        RepositoryMock.VerifyNoOtherCalls();
    }
}
