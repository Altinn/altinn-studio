using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Models;
using Altinn.App.Tests.Common.Auth;
using KS.Fiks.ASiC_E;
using KS.Fiks.Crypto;
using KS.Fiks.IO.Crypto.Asic;
using KS.Fiks.IO.Send.Client;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Altinn.App.Clients.Fiks.Tests.FiksIO;

/// <summary>The shipped KS sender with a fake HTTP catalog and send API.</summary>
public sealed class RealFiksIO
{
    public enum CatalogAnswer
    {
        PublicKey,
        NotFound,
        EmptyKey,
        PublicKeyWithoutCertificate,
        ServerError,
    }

    private static readonly Lazy<(string Certificate, string PublicKey, string PrivateKey)> _recipientKeys = new(() =>
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=recipient", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(1)
        );
        return (
            certificate.ExportCertificatePem(),
            rsa.ExportSubjectPublicKeyInfoPem(),
            rsa.ExportPkcs8PrivateKeyPem()
        );
    });

    /// <summary>What the catalog answers when asked for the recipient's public key.</summary>
    public CatalogAnswer RecipientKey { get; init; } = CatalogAnswer.PublicKey;

    /// <summary>What the send API answers.</summary>
    public HttpStatusCode SendStatus { get; init; } = HttpStatusCode.Accepted;

    /// <summary>The encrypted package of the last accepted send.</summary>
    public byte[]? SentPackage { get; private set; }

    public Action? OnPost { get; init; }
    public List<Uri> Requests { get; } = [];
    public string? IntegrationPassword { get; private set; }

    public async Task<FiksIOMessageResponse> Send(FiksIOMessageRequest request)
    {
        await using var fixture = CreateFixture();
        return await fixture.FiksIOClient.SendMessage(request);
    }

    internal TestFixture CreateFixture(Action<IServiceCollection>? configure = null)
    {
        var fixture = TestFixture.Create(services =>
        {
            services.AddFiksIOClient();
            configure?.Invoke(services);
        });
        fixture
            .HttpClientFactoryMock.Setup(x => x.CreateClient(nameof(FiksIOSender)))
            .Returns(() => new HttpClient(new FakeFiksApi(this)));
        fixture
            .MaskinportenClientMock.Setup(x =>
                x.GetAccessToken(
                    It.Is<IEnumerable<string>>(s => s.Single() == "ks:fiks"),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(JwtToken.Parse(TestAuthentication.GetServiceOwnerToken()));
        return fixture;
    }

    /// <summary>The exception a send through the app's Fiks IO client ends in.</summary>
    public static async Task<Exception> SendFailure(
        CatalogAnswer recipientKey = CatalogAnswer.PublicKey,
        HttpStatusCode sendStatus = HttpStatusCode.Accepted,
        Guid? recipient = null
    )
    {
        var fiksIO = new RealFiksIO { RecipientKey = recipientKey, SendStatus = sendStatus };
        var request = new FiksIOMessageRequest(
            recipient ?? Guid.NewGuid(),
            "no.ks.fiks.arkiv.v1.arkivering.arkivmelding.opprett",
            Guid.NewGuid(),
            [new FiksIOMessagePayload("arkivmelding.xml", "content"u8.ToArray())]
        );

        return await Assert.ThrowsAnyAsync<Exception>(() => fiksIO.Send(request));
    }

    /// <summary>Decrypts <see cref="SentPackage"/> the way a recipient does.</summary>
    public async Task<IReadOnlyList<(string Filename, string Content)>> DecryptSentPackage()
    {
        Assert.NotNull(SentPackage);
        var decrypter = new AsicDecrypter(DecryptionService.Create(_recipientKeys.Value.PrivateKey));
        var payloads = await decrypter.DecryptAndExtractPayloads(
            Task.FromResult<Stream>(new MemoryStream(SentPackage))
        );
        return [.. payloads.Select(x => (x.Filename, ReadToEnd(x.Payload)))];
    }

    /// <summary>Verifies the signature of <see cref="SentPackage"/> and returns the certificate it was made with.</summary>
    public byte[] VerifySentPackageSignature()
    {
        Assert.NotNull(SentPackage);
        using var package = DecryptionService
            .Create(_recipientKeys.Value.PrivateKey)
            .Decrypt(new MemoryStream(SentPackage));
        var manifest = new AsiceVerifier().Verify(package);
        Assert.NotNull(manifest);
        return Assert.Single(manifest.certificate).certificate1;
    }

    private static string ReadToEnd(Stream stream)
    {
        stream.Position = 0;
        return new StreamReader(stream).ReadToEnd();
    }

    private sealed class FakeFiksApi(RealFiksIO owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            owner.Requests.Add(request.RequestUri!);
            string path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/katalog/", StringComparison.Ordinal))
            {
                return owner.RecipientKey switch
                {
                    CatalogAnswer.PublicKey => Json(new { nokkel = _recipientKeys.Value.Certificate }),
                    CatalogAnswer.PublicKeyWithoutCertificate => Json(new { nokkel = _recipientKeys.Value.PublicKey }),
                    CatalogAnswer.EmptyKey => Json(new { nokkel = "" }),
                    CatalogAnswer.NotFound => new HttpResponseMessage(HttpStatusCode.NotFound),
                    _ => new HttpResponseMessage(HttpStatusCode.InternalServerError),
                };
            }

            owner.OnPost?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (owner.SendStatus != HttpStatusCode.Accepted)
                return new HttpResponseMessage(owner.SendStatus);

            var multipart = Assert.IsType<MultipartFormDataContent>(request.Content);
            owner.IntegrationPassword = request.Headers.GetValues("IntegrasjonPassord").Single();
            var data = multipart.SingleOrDefault(x => x.Headers.ContentDisposition?.Name?.Trim('"') == "data");
            if (data is not null)
                owner.SentPackage = await data.ReadAsByteArrayAsync(cancellationToken);
            var metadata = multipart.Single(x => x.Headers.ContentDisposition?.Name?.Trim('"') == "metadata");
            var sent = JsonNode.Parse(await metadata.ReadAsStringAsync(cancellationToken))!;
            sent["meldingId"] = Guid.NewGuid();
            return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = Json(sent).Content };
        }

        private static HttpResponseMessage Json(object body) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    System.Text.Json.JsonSerializer.Serialize(body),
                    Encoding.UTF8,
                    "application/json"
                ),
            };
    }
}
