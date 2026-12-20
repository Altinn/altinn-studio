using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using KS.Fiks.Crypto;
using KS.Fiks.IO.Client.Amqp;
using KS.Fiks.IO.Crypto.Asic;
using Ks.Fiks.Maskinporten.Client;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ExternalFiksIOClient = KS.Fiks.IO.Client.FiksIOClient;
using ExternalFiksIOConfiguration = KS.Fiks.IO.Client.Configuration.FiksIOConfiguration;
using IExternalFiksIOClient = KS.Fiks.IO.Client.IFiksIOClient;

namespace Altinn.App.Clients.Fiks.Tests.FiksIO;

/// <summary>
/// The KS Fiks IO client as shipped, in front of fake Fiks IO catalog and send APIs and without an AMQP
/// connection, so tests see the exceptions and packages the real package produces.
/// </summary>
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

    public Task<IExternalFiksIOClient> CreateClient(ExternalFiksIOConfiguration configuration)
    {
        var ownAccountId = configuration.KontoConfiguration.KontoId;
        var maskinporten = new Mock<IMaskinportenClient>();
        maskinporten.Setup(x => x.GetAccessToken(It.IsAny<string>())).ReturnsAsync(new MaskinportenToken("token", 120));
        var amqp = new Mock<IAmqpHandler>();
        amqp.Setup(x => x.IsOpenAsync()).ReturnsAsync(true);

        return CreateAsync();

        async Task<IExternalFiksIOClient> CreateAsync() =>
            await ExternalFiksIOClient.CreateAsync(
                configuration,
                NullLoggerFactory.Instance,
                new HttpClient(new FakeFiksApi(this, ownAccountId)),
                maskinportenClient: maskinporten.Object,
                amqpHandler: amqp.Object
            );
    }

    /// <summary>Sends through the app's Fiks IO client, which builds its KS client with <see cref="CreateClient"/>.</summary>
    public async Task<FiksIOMessageResponse> Send(FiksIOMessageRequest request)
    {
        await using var fixture = TestFixture.Create(services => services.AddFiksIOClient());
        fixture
            .FiksIOClientFactoryMock.Setup(x =>
                x.CreateClient(It.IsAny<ExternalFiksIOConfiguration>(), It.IsAny<IAmqpWatcher>())
            )
            .Returns((ExternalFiksIOConfiguration configuration, IAmqpWatcher _) => CreateClient(configuration));

        return await fixture.FiksIOClient.SendMessage(request);
    }

    /// <summary>The exception a send through the app's Fiks IO client ends in.</summary>
    public static async Task<Exception> SendFailure(
        CatalogAnswer recipientKey = CatalogAnswer.PublicKey,
        HttpStatusCode sendStatus = HttpStatusCode.Accepted,
        Guid? recipient = null,
        params string[] filenames
    )
    {
        var fiksIO = new RealFiksIO { RecipientKey = recipientKey, SendStatus = sendStatus };
        var request = new FiksIOMessageRequest(
            recipient ?? Guid.NewGuid(),
            "no.ks.fiks.arkiv.v1.arkivering.arkivmelding.opprett",
            Guid.NewGuid(),
            [
                .. (filenames.Length > 0 ? filenames : ["arkivmelding.xml"]).Select(x => new FiksIOMessagePayload(
                    x,
                    Encoding.UTF8.GetBytes("content")
                )),
            ]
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

    private static string ReadToEnd(Stream stream)
    {
        stream.Position = 0;
        return new StreamReader(stream).ReadToEnd();
    }

    private sealed class FakeFiksApi(RealFiksIO owner, Guid ownAccountId) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string path = request.RequestUri!.AbsolutePath;

            // At startup the client reads the app's own public key; none is registered here.
            if (path.Contains($"/kontoer/{ownAccountId}/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);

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

            if (owner.SendStatus != HttpStatusCode.Accepted)
                return new HttpResponseMessage(owner.SendStatus);

            var multipart = Assert.IsType<MultipartFormDataContent>(request.Content);
            var data = multipart.Single(x => x.Headers.ContentDisposition?.Name?.Trim('"') == "data");
            owner.SentPackage = await data.ReadAsByteArrayAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = Json(
                    new
                    {
                        meldingId = Guid.NewGuid(),
                        meldingType = "sent",
                        avsenderKontoId = ownAccountId,
                        mottakerKontoId = Guid.NewGuid(),
                        ttl = 1000,
                    }
                ).Content,
            };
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
