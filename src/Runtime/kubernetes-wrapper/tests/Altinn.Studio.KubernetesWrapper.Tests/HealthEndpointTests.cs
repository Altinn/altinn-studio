using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Altinn.Studio.KubernetesWrapper.Tests;

/// <summary>
/// The probes, on the paths every service answers them on.
/// </summary>
internal sealed class HealthEndpointTests
{
    [Test]
    [Arguments("/health/live")]
    [Arguments("/health/ready")]
    [Arguments("/health")]
    public async Task HealthEndpoint_AnswersHealthy(string path)
    {
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("Healthy");
    }
}
