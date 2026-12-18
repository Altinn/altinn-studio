using System.Net;
using System.Text.Json;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Api.Tests.Controllers;

internal static class ProcessStatusProblemAssertions
{
    public static async Task AssertResponse(HttpResponseMessage response, ProcessStatus expectedStatus)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        string responseContent = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(responseContent);
        JsonElement root = document.RootElement;
        Assert.Equivalent(
            new[] { "type", "title", "status", "detail", "processStatus" },
            root.EnumerateObject().Select(property => property.Name),
            strict: true
        );
        Assert.True(root.TryGetProperty("type", out JsonElement type), responseContent);
        Assert.Equal("instance-processing", type.GetString());
        Assert.Equal("Instance mutation blocked.", root.GetProperty("title").GetString());
        Assert.Equal(409, root.GetProperty("status").GetInt32());
        Assert.Contains($"'{expectedStatus.ToString().ToLowerInvariant()}'", root.GetProperty("detail").GetString());
        Assert.Equal(expectedStatus.ToString().ToLowerInvariant(), root.GetProperty("processStatus").GetString());
    }
}
