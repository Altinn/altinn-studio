using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Altinn.Platform.Storage.Interface.Models;
using Xunit.Abstractions;

namespace Altinn.App.Integration.Tests.Signing;

/// <summary>
/// Compares the form data Storage archives with the hash in the sign document. The data Storage archives must be the
/// data that was signed.
/// </summary>
internal static class SignatureHashes
{
    /// <summary>
    /// Whether the SHA-256 of the form data Storage holds is the hash in the instance's one sign document.
    /// </summary>
    internal static async Task<bool> StoredDataMatchesSignature(
        AppFixture fixture,
        AppFixture.ReadApiResponse<Instance> created,
        Guid modelId,
        ITestOutputHelper output
    )
    {
        // Only the service owner may read the sign document.
        string serviceOwnerToken = await fixture.Auth.GetServiceOwnerToken();
        Instance instance = await ReadInstance(fixture, created);
        DataElement signature = Assert.Single(instance.Data, d => d.DataType == "signatures");
        using JsonDocument signDocument = JsonDocument.Parse(
            await ReadStorageBytes(fixture, instance.Id, Guid.Parse(signature.Id), serviceOwnerToken)
        );
        JsonElement elementSignature = Assert.Single(
            signDocument.RootElement.GetProperty("dataElementSignatures").EnumerateArray()
        );
        Assert.Equal(modelId.ToString(), elementSignature.GetProperty("dataElementId").GetString());
        string signedHash =
            elementSignature.GetProperty("sha256Hash").GetString()
            ?? throw new InvalidOperationException("The sign document has no hash");

        byte[] stored = await ReadStorageBytes(fixture, instance.Id, modelId, serviceOwnerToken);
        string storedHash = Convert.ToHexString(SHA256.HashData(stored)).ToLowerInvariant();
        DataElement model = instance.Data.Single(d => d.Id == modelId.ToString());

        output.WriteLine($"Process: task {instance.Process.CurrentTask?.ElementId ?? "(ended)"}");
        output.WriteLine($"Signed at {signature.Created:O}, model last changed {model.LastChanged:O}");
        output.WriteLine($"Signed hash {signedHash}\nStored hash {storedHash}");
        output.WriteLine($"Stored now:\n{Encoding.UTF8.GetString(stored)}");

        return signedHash == storedHash;
    }

    /// <summary>
    /// The instance as the service owner reads it, with the sign documents, which the user cannot read.
    /// </summary>
    internal static async Task<Instance> ReadInstance(AppFixture fixture, AppFixture.ReadApiResponse<Instance> created)
    {
        using var response = await fixture.Instances.Get(await fixture.Auth.GetServiceOwnerToken(), created);
        using var read = await response.Read<Instance>();
        Assert.Equal(HttpStatusCode.OK, read.Response.StatusCode);
        return read.Data.Model ?? throw new InvalidOperationException("The response has no instance");
    }

    /// <summary>
    /// The bytes Storage holds for the element, read from Storage itself, so that nothing in the app reshapes them.
    /// </summary>
    internal static async Task<byte[]> ReadStorageBytes(
        AppFixture fixture,
        string instanceId,
        Guid dataElementId,
        string token
    )
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/storage/api/v1/instances/{instanceId}/data/{dataElementId}"
        );
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await fixture.GetAppClient().SendAsync(request);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {Encoding.UTF8.GetString(body)}");
        return body;
    }
}
