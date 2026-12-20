using System.Net;
using Altinn.App.Clients.Fiks.FiksIO;
using Altinn.App.Core.Features.Maskinporten.Exceptions;
using KS.Fiks.ASiC_E;
using KS.Fiks.ASiC_E.Model;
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
    [InlineData(CatalogAnswer.NotFound, HttpStatusCode.Accepted, false, new string[0], Verdict.RecipientNotFound)]
    [InlineData(CatalogAnswer.EmptyKey, HttpStatusCode.Accepted, false, new string[0], Verdict.RecipientNotFound)]
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.Accepted, true, new string[0], Verdict.RecipientNotFound)]
    // A missing recipient fails at the catalog, so a 404 from the send API is no verdict on the recipient.
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.NotFound, false, new string[0], Verdict.Retry)]
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.Unauthorized, false, new string[0], Verdict.CredentialsRefused)]
    [InlineData(
        CatalogAnswer.PublicKey,
        HttpStatusCode.Accepted,
        false,
        new[] { "a.pdf", "a.pdf" },
        Verdict.MessageRefused
    )]
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.Accepted, false, new[] { "mimetype" }, Verdict.MessageRefused)]
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.Accepted, false, new[] { "META-INF" }, Verdict.MessageRefused)]
    [InlineData(
        CatalogAnswer.PublicKey,
        HttpStatusCode.Accepted,
        false,
        new[] { "mappe\\a.pdf" },
        Verdict.MessageRefused
    )]
    [InlineData(
        CatalogAnswer.PublicKey,
        HttpStatusCode.Accepted,
        false,
        new string[] { "arkivmelding.xml", null! },
        Verdict.MessageRefused
    )]
    [InlineData(
        CatalogAnswer.PublicKeyWithoutCertificate,
        HttpStatusCode.Accepted,
        false,
        new string[0],
        Verdict.Retry
    )]
    [InlineData(CatalogAnswer.ServerError, HttpStatusCode.Accepted, false, new string[0], Verdict.Retry)]
    [InlineData(CatalogAnswer.PublicKey, HttpStatusCode.InternalServerError, false, new string[0], Verdict.Retry)]
    public async Task ASendFailure_IsClassifiedByWhoCanFixIt(
        CatalogAnswer recipientKey,
        HttpStatusCode sendStatus,
        bool emptyRecipient,
        string[] filenames,
        Verdict expected
    )
    {
        Exception failure = await RealFiksIO.SendFailure(
            recipientKey,
            sendStatus,
            emptyRecipient ? Guid.Empty : null,
            filenames
        );

        Assert.Equal(expected, Classify(failure));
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
    public void AMissingPackageEntry_IsRetried()
    {
        using var builder = AsiceBuilder.Create(Stream.Null, MessageDigestAlgorithm.SHA256, ManifestSpec.Cades, null);
        var archive = builder.Build();
        var failure = Assert.Throws<ArgumentNullException>(() => archive.AddEntry(Stream.Null, null));

        Assert.Equal(Verdict.Retry, Classify(failure));
    }

    [Fact]
    public void EveryOtherFailure_IsRetried()
    {
        Exception[] transientOrUnknown =
        [
            new TimeoutException("Fiks unavailable"),
            new HttpRequestException("connection reset"),
            new OperationCanceledException("attempt deadline"),
            new ArgumentNullException("fileName"),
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
