using System.Net;
using Altinn.App.Clients.Fiks.Exceptions;
using Altinn.App.Clients.Fiks.Extensions;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Features.Maskinporten.Exceptions;
using CatalogAnswer = Altinn.App.Clients.Fiks.Tests.FiksIO.RealFiksIO.CatalogAnswer;

namespace Altinn.App.Clients.Fiks.Tests.FiksIO;

/// <summary>
/// The send-failure classification `FiksArkivServiceTask` branches its catch arms on: only failures that
/// provably fail identically on every retry may match a predicate at all, and the predicates split them
/// by who remediates — case-level ends the task, app-level fails the workflow for the operator. The failures
/// come from the shipped Fiks IO client, so a changed exception in a new version fails here.
/// </summary>
public class FiksIOSendFailureTest
{
    public enum Verdict
    {
        Retry,
        RecipientNotFound,
        CredentialsRefused,
        MessageRefused,
    }

    [Theory]
    [InlineData(CatalogAnswer.NotFound, HttpStatusCode.Accepted, false, Verdict.RecipientNotFound)]
    [InlineData(CatalogAnswer.EmptyKey, HttpStatusCode.Accepted, false, Verdict.RecipientNotFound)]
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.Accepted, true, Verdict.RecipientNotFound)]
    // A missing recipient fails at the catalog, so a 404 from the send API is no verdict on the recipient.
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.NotFound, false, Verdict.Retry)]
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.Unauthorized, false, Verdict.CredentialsRefused)]
    [InlineData(CatalogAnswer.PublicKeyWithoutCertificate, HttpStatusCode.Accepted, false, Verdict.Retry)]
    [InlineData(CatalogAnswer.ServerError, HttpStatusCode.Accepted, false, Verdict.Retry)]
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.InternalServerError, false, Verdict.Retry)]
    public async Task ASendFailure_IsClassifiedByWhoCanFixIt(
        CatalogAnswer recipientKey,
        HttpStatusCode sendStatus,
        bool emptyRecipient,
        Verdict expected
    )
    {
        Exception failure = await RealFiksIO.SendFailure(recipientKey, sendStatus, emptyRecipient ? Guid.Empty : null);

        Assert.Equal(expected, Classify(failure));
    }

    public static TheoryData<string[]> PackageFilenames =>
        [
            ["arkivmelding.xml", null!],
            [""],
            ["folder/"],
            ["folder\\a.pdf"],
            ["C:a.pdf"],
            ["."],
            [".."],
            ["MimeType"],
            ["folder/meta-INF"],
            ["folder/a.pdf", "a.pdf"],
            ["a.pdf", "A.pdf"],
            ["   "],
            ["META-INF/a.pdf", "mimetype.pdf", "1:b"],
            ["a\0b"],
            ["a\uD800b"],
            ["a\uDC00b"],
            ["a\uFFFFb"],
            ["a\nb"],
            ["a\tb"],
            ["a\U0001F600b"],
            [new string('å', 32767) + "x"],
            [new string('å', 32768)],
        ];

    [Theory]
    [MemberData(nameof(PackageFilenames), DisableDiscoveryEnumeration = true)]
    public async Task ValidatePackageFilenames_RefusesTheSameNamesAsTheKsPackageWriter(string[] filenames)
    {
        await using var fixture = new RealFiksIO().CreateFixture();
        var request = new FiksIOMessageRequest(
            Guid.NewGuid(),
            "test",
            Guid.NewGuid(),
            filenames.Select(name => new FiksIOMessagePayload(name, "content"u8.ToArray()))
        );

        var ks = await fixture.FiksIOClient.InitializeFiksIOClient(reuseOpenClient: true);
        Exception? ksFailure = await Record.ExceptionAsync(() =>
            ks.Send(request.ToMeldingRequest(ks.KontoId), request.ToPayload(), CancellationToken.None)
        );

        Exception? failure = Record.Exception(() => filenames.ValidatePackageFilenames());
        if (ksFailure is null)
            Assert.Null(failure);
        else
        {
            Assert.True(
                ksFailure is ArgumentException or InvalidOperationException { InnerException: ArgumentException },
                ksFailure.ToString()
            );
            Assert.IsType<FiksIOPayloadException>(failure);
            Assert.Equal(Verdict.MessageRefused, Classify(failure));
        }
    }

    /// <summary>
    /// Load-bearing: <c>MaskinportenException</c> wraps transport failures and 5xx as well as refusals, and
    /// even a genuine refusal can heal (key rollover, clock skew) — not deterministic, so it must retry
    /// rather than end the task or fail the workflow over what may be a passing outage.
    /// </summary>
    [Fact]
    public void AMaskinportenFailure_IsRetried()
    {
        Assert.Equal(Verdict.Retry, Classify(new MaskinportenAuthenticationException("token request refused")));
    }

    [Fact]
    public void EveryOtherFailure_IsRetried()
    {
        Exception[] transientOrUnknown =
        [
            new TimeoutException("Fiks unavailable"),
            new HttpRequestException("connection reset"),
            new OperationCanceledException("attempt deadline"),
        ];

        Assert.All(transientOrUnknown, exception => Assert.Equal(Verdict.Retry, Classify(exception)));
    }

    private static Verdict Classify(Exception exception)
    {
        Verdict[] verdicts =
        [
            .. FiksIOSendFailure.IsRecipientNotFound(exception) ? [Verdict.RecipientNotFound] : Array.Empty<Verdict>(),
            .. FiksIOSendFailure.IsCredentialsRefused(exception)
                ? [Verdict.CredentialsRefused]
                : Array.Empty<Verdict>(),
            .. FiksIOSendFailure.IsMessageRefused(exception) ? [Verdict.MessageRefused] : Array.Empty<Verdict>(),
        ];
        return Assert.Single(verdicts is [] ? [Verdict.Retry] : verdicts);
    }
}
