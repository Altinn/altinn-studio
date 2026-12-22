using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Designer.Tests.Controllers.ResourceAdminController;

public class GetEuroVocTests
    : ResourceAdminControllerTestsBaseClass<GetEuroVocTests>,
        IClassFixture<WebApplicationFactory<Program>>
{
    public GetEuroVocTests(WebApplicationFactory<Program> factory)
        : base(factory) { }

    [Fact]
    public async Task GetEuroVoc()
    {
        //Arrange
        string uri = $"{VersionPrefix}/ttd/resources/eurovoc";
        using HttpRequestMessage httpRequestMessage = new HttpRequestMessage(HttpMethod.Get, uri);

        //Act
        using HttpResponseMessage res = await HttpClient.SendAsync(httpRequestMessage);
        string content = await res.Content.ReadAsStringAsync();
        List<EuroVocTerm> euroVocTerms = System.Text.Json.JsonSerializer.Deserialize<List<EuroVocTerm>>(
            content,
            new System.Text.Json.JsonSerializerOptions()
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            }
        );

        //Assert
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("https://data.norge.no/reference-data/eu/eurovocs", Assert.Single(DataNorge.Requests).ToString());
        Assert.Equal(7403, euroVocTerms.Count);
    }
}
