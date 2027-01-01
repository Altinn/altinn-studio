using System.Net;
using System.Text;
using System.Text.Json;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Features.ExternalApi;
using Altinn.App.Core.Features.Maskinporten.Exceptions;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Features.Payment;
using Altinn.App.Core.Features.Payment.Exceptions;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Services;
using Altinn.App.Core.Features.Signing.Exceptions;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using Moq.Language.Flow;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>
/// No PDF is made when a service fails, since it would be stored without what the service has. It is made again until it
/// works, whatever the service answered, since nobody can tell whether a refusal will last.
/// </summary>
public class ServiceFailureTests
{
    private const string Input = """
        {"id":"navn","type":"Input","dataModelBindings":{"simpleBinding":"navn"}}
        """;

    private static readonly Skjema _data = new() { Navn = "Kari" };

    private static readonly Dictionary<string, Func<Exception, PrintTestApp>> _apps = new()
    {
        ["signees"] = cause => WithFailingSignees(new SigningException("Failed to look up party.", cause)),
        ["payment"] = cause => WithFailingPayment(cause),
        ["options"] = WithFailingOptions,
        ["data list"] = WithFailingDataList,
    };

    private static readonly string[] _ofTheApp = ["payment", "options", "data list"];

    public static TheoryData<string, int?> PassingFailures => Combine<int?>(_ofTheApp, [null, 400, 404, 503]);

    public static TheoryData<string, int> PlatformFailures => Combine(["signees", .. _ofTheApp], [401, 403, 404, 503]);

    private static TheoryData<string, TStatus> Combine<TStatus>(string[] services, TStatus[] statuses)
    {
        TheoryData<string, TStatus> failures = [];
        foreach (string service in services)
        {
            foreach (TStatus status in statuses)
            {
                failures.Add(service, status);
            }
        }

        return failures;
    }

    [Theory]
    [MemberData(nameof(PassingFailures))]
    public async Task ServiceThatFails_StopsThePdfUntilItWorks(string service, int? status) =>
        await AssertStopsForNow(service, new HttpRequestException("Nede", null, (HttpStatusCode?)status));

    /// <summary>The platform can refuse for a while too, such as when Storage cannot ask Altinn Authorization.</summary>
    [Theory]
    [MemberData(nameof(PlatformFailures))]
    public async Task PlatformThatFails_StopsThePdfUntilItWorks(string service, int status)
    {
        await AssertStopsForNow(service, new PlatformHttpException((HttpStatusCode)status, "Platform"));
        await AssertStopsForNow(service, new MaskinportenAuthenticationException($"Maskinporten answered {status}"));
        await AssertStopsForNow(
            service,
            new MaskinportenAuthenticationException(
                "Authentication with Altinn failed",
                new HttpRequestException("Exchange", null, (HttpStatusCode)status)
            )
        );
    }

    [Fact]
    public async Task PaymentOrSignaturesThatCannotBeRead_StopThePdf()
    {
        var payment = new PaymentException("Checkout information is missing in the response from Nets");
        var signees = new SigningException("Could not get signee");

        Assert.Same(payment, (await GetFailure(WithFailingPayment(payment))).InnerException);
        Assert.Same(signees, (await GetFailure(WithFailingSignees(signees))).InnerException);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("")]
    public async Task StoredPaymentOrSignatureThatIsNotOne_StopsThePdf(string content)
    {
        PrintTestApp payment = WithPayment().WithService<IPaymentService, PaymentService>();
        PrintTestApp signees = WithSignees()
            .WithService<ISigningService, SigningService>()
            .WithService<ISigneeContextsManager, SigneeContextsManager>()
            .WithService<ISignDocumentManager, SignDocumentManager>();
        signees.Mock<ISigningDelegationService>();
        signees.Mock<ISigningCallToActionService>();
        signees.Mock<IAuthorizationClient>();

        AssertIsAboutContent(await GetFailure(payment.WithUpload("betalingsdata", content)));
        AssertIsAboutContent(await GetFailure(signees.WithUpload("signatur", content)));

        static void AssertIsAboutContent(PdfGenerationException failure) =>
            Assert.True(
                failure.InnerException is JsonException
                    || failure.InnerException?.Message.Contains("deserialize", StringComparison.Ordinal) is true,
                failure.ToString()
            );
    }

    [Fact]
    public async Task PaymentAndSignaturesThatTheAppHasNotSetUp_StopThePdfForGood()
    {
        PrintTestApp payment = WithFailingPayment(new PaymentException("No calculator"), hasCalculator: false);
        PrintTestApp signees = WithFailingSignees(
            new ApplicationConfigException("Not set up"),
            signatureDataType: null
        );

        foreach (PrintTestApp app in new[] { payment, signees })
        {
            Assert.True((await Assert.ThrowsAsync<PdfGenerationException>(() => app.Build(_data))).IsPermanent);
        }
    }

    public static TheoryData<Exception> ClientFailures =>
        [
            new InvalidOperationException("Kari has no role"),
            new HttpRequestException("Kari has no role", null, HttpStatusCode.NotFound),
            new TaskCanceledException("Kari has no role"),
        ];

    [Theory]
    [MemberData(nameof(ClientFailures))]
    public async Task ExternalApiThatFails_StopsThePdfUntilItWorks_AndIsNamedWithoutWhatItsClientSays(Exception cause)
    {
        PrintTestApp app = WithExternalApi(api => api.ThrowsAsync(cause));

        PdfGenerationException failure = await GetFailure(app);

        Assert.Equal("The external API rolle could not be read.", failure.Message);
        Assert.Same(cause, failure.InnerException);
    }

    [Fact]
    public async Task ExternalApiWhoseAnswerIsNotJson_StopsThePdfUntilItWorks()
    {
        PrintTestApp app = WithExternalApi(api =>
            api.ReturnsAsync(new ExternalApiDataResult(new { Navn = typeof(string) }, true))
        );

        Assert.IsType<NotSupportedException>((await GetFailure(app)).InnerException);
    }

    [Fact]
    public async Task ExternalApiThatTheAppDoesNotHave_StopsThePdfForGood_AndIsNamed()
    {
        PrintTestApp app = WithExternalApi(api => api.ReturnsAsync(new ExternalApiDataResult(null, false)));

        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Build(_data));

        Assert.True(failure.IsPermanent);
        Assert.Equal("The app does not have the external API rolle.", failure.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.UnprocessableEntity, true)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, false)]
    [InlineData(HttpStatusCode.FailedDependency, false)]
    [InlineData(HttpStatusCode.RequestTimeout, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task OnlyADocumentThatThePdfServiceCannotPrint_StopsThePdfForGood(
        HttpStatusCode status,
        bool isPermanent
    )
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", Input);

        var exception = await Assert.ThrowsAsync<PdfGenerationException>(() =>
            app.MakePdf(_data, status, answer: "{}")
        );

        Assert.Equal(isPermanent, exception.IsPermanent);
    }

    [Theory]
    [InlineData("https://eksempel.no/borte.svg")]
    [InlineData("https://eksempel.no/stor.svg")]
    [InlineData("https://avslag.eksempel.no/fisk.svg")]
    [InlineData("https://stille.eksempel.no/fisk.svg")]
    [InlineData("https://omvei.eksempel.no/fisk.svg")]
    public async Task PictureOnTheWebThatCannotBeFetched_StopsThePdfUntilItCan(string address)
    {
        foreach (PrintTestApp app in new[] { WithImage(address), WithLogo(address) })
        {
            app.WithFile("https://eksempel.no/stor.svg", new string(' ', 10 * 1024 * 1024 + 1));

            await GetFailure(app);
        }

        Assert.Contains(address, (await GetFailure(WithImage(address))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.NotModified)]
    [InlineData(HttpStatusCode.UseProxy)]
    public async Task PictureWhoseServerDoesNotRedirect_StopsThePdf_AlsoWhenTheAnswerNamesAnotherAddress(
        HttpStatusCode status
    )
    {
        PrintTestApp app = WithImage($"https://omvei.eksempel.no/{(int)status}")
            .WithFile("https://omvei.eksempel.no/ny.svg", "another picture");

        await GetFailure(app);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task PictureWhoseServerRedirectsToHttp_IsFetchedWithHttps(HttpStatusCode status)
    {
        PrintTestApp app = WithImage($"https://omvei.eksempel.no/{(int)status}")
            .WithFile("https://omvei.eksempel.no/ny.svg", "fisk");

        PdfDocument document = await app.Build(_data);

        var page = Assert.IsType<Group>(document.Blocks[^1]);
        var image = Assert.IsType<Image>(Assert.Single(page.Blocks));
        Assert.Equal("fisk", Encoding.UTF8.GetString(image.Data ?? []));
    }

    [Theory]
    [InlineData(HttpStatusCode.FailedDependency, "whole")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "damaged")]
    public async Task PictureOnTheWeb_IsFetchedAgainOnlyWhenOneWasDamaged(HttpStatusCode status, string expected)
    {
        const string address = "https://eksempel.no/fisk.svg";
        PrintTestApp app = WithImage(address).WithFile(address, "damaged");

        IReadOnlyList<string> documents = await app.SendTwice(
            _data,
            status,
            change: () => app.WithFile(address, "whole")
        );

        string data = Convert.ToBase64String(Encoding.UTF8.GetBytes(expected));
        Assert.Contains(data, documents[1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("borte.svg")]
    [InlineData("data:image/svg+xml;base64,Kari!")]
    public async Task PictureThatTheAppItselfLacks_StopsThePdfForGood(string address)
    {
        foreach (PrintTestApp app in new[] { WithImage(address), WithLogo(address) })
        {
            var failure = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Build(_data));

            Assert.True(failure.IsPermanent);
        }
    }

    [Theory]
    [InlineData("https://eksempel.no/{z}/{x}/{y}.png")]
    [InlineData("kart/{z}/{x}/{y}.png")]
    public async Task MapThatCannotBeFetched_StopsThePdf_WithoutSayingWhereTheUserIs(string address)
    {
        PrintTestApp app = new PrintTestApp().WithPage(
            "Side1",
            $$"""{"id":"kart","type":"Map","layers":[{"url":"{{address}}"}],"dataModelBindings":{"simpleBinding":"navn"} }"""
        );

        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() =>
            app.Build(new Skjema { Navn = "59.9139,10.7522" })
        );

        Assert.Contains(address, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("34725", failure.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://eksempel.no/Kari.svg")]
    [InlineData("Kari.svg")]
    public async Task LogoWithAnAnswerInItsAddress_StopsThePdf_WithoutSayingTheAnswer(string address)
    {
        PrintTestApp app = WithLogo("{0}", variable: "navn");

        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Build(new Skjema { Navn = address }));

        Assert.Contains("appLogo.url", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Kari", failure.ToString(), StringComparison.Ordinal);
    }

    private static PrintTestApp WithImage(string address) =>
        new PrintTestApp().WithPage(
            "Side1",
            $$$"""{"id":"b","type":"Image","image":{"src":{"nb":"{{{address}}}"} } }"""
        );

    private static PrintTestApp WithLogo(string address, string? variable = null)
    {
        PrintTestApp app = new PrintTestApp().WithPage("Side1", Input).WithText("appLogo.url", address, variable);
        app.Metadata.Logo = new Core.Models.Logo { Source = "resource" };
        return app;
    }

    private static async Task<PdfGenerationException> GetFailure(PrintTestApp app)
    {
        var failure = await Assert.ThrowsAsync<PdfGenerationException>(() => app.Build(_data));
        Assert.False(failure.IsPermanent);
        return failure;
    }

    private static async Task AssertStopsForNow(string service, Exception cause)
    {
        Exception? exception = await Record.ExceptionAsync(() => _apps[service](cause).Build(_data));

        Assert.Contains(cause, GetCauses(exception));
        Assert.IsNotType<PdfGenerationException>(exception);
    }

    private static IEnumerable<Exception> GetCauses(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            yield return exception;
        }
    }

    private static PrintTestApp WithSignees(string? signatureDataType = "signatur") =>
        new PrintTestApp()
            .WithTask(
                PrintTestApp.TaskId,
                new AltinnTaskExtension
                {
                    TaskType = "signing",
                    SignatureConfiguration = new AltinnSignatureConfiguration { SignatureDataType = signatureDataType },
                }
            )
            .WithPage("Side1", Input)
            .WithPdfLayout("""{"id":"signatarer","type":"SigneeList"}""");

    private static PrintTestApp WithFailingSignees(Exception exception, string? signatureDataType = "signatur")
    {
        PrintTestApp app = WithSignees(signatureDataType);
        app.Mock<ISigningService>()
            .Setup(signing =>
                signing.GetSigneeContexts(
                    It.IsAny<IInstanceDataAccessor>(),
                    It.IsAny<AltinnSignatureConfiguration>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(exception);
        return app;
    }

    private static PrintTestApp WithPayment(bool hasCalculator = true)
    {
        PrintTestApp app = new PrintTestApp()
            .WithTask(
                PrintTestApp.TaskId,
                new AltinnTaskExtension
                {
                    TaskType = "payment",
                    PaymentConfiguration = new AltinnPaymentConfiguration
                    {
                        PaymentDataType = "betalingsdata",
                        PaymentReceiptPdfDataType = "kvittering",
                    },
                }
            )
            .WithPage("Side1", Input)
            .WithPdfLayout("""{"id":"betaling","type":"Payment"}""");
        if (hasCalculator)
        {
            app.Mock<IOrderDetailsCalculator>();
        }

        return app;
    }

    private static PrintTestApp WithFailingPayment(Exception exception, bool hasCalculator = true)
    {
        PrintTestApp app = WithPayment(hasCalculator);
        app.Mock<IPaymentService>()
            .Setup(payments =>
                payments.CheckPaymentStatus(
                    It.IsAny<Instance>(),
                    It.IsAny<ValidAltinnPaymentConfiguration>(),
                    PrintTestApp.TaskId,
                    "nb",
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(exception);
        return app;
    }

    private static PrintTestApp WithFailingOptions(Exception exception)
    {
        PrintTestApp app = new PrintTestApp().WithPage(
            "Side1",
            """{"id":"valg","type":"Dropdown","dataModelBindings":{"simpleBinding":"navn"},"optionsId":"skoler"}"""
        );
        app.Mock<IAppOptionsService>()
            .Setup(options => options.GetOptions("skoler", It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
            .ThrowsAsync(exception);
        return app;
    }

    private static PrintTestApp WithExternalApi(Action<ISetup<IExternalApiService, Task<ExternalApiDataResult>>> setUp)
    {
        PrintTestApp app = new PrintTestApp().WithPage(
            "Side1",
            """{"id":"tekst","type":"Paragraph","textResourceBindings":{"title":["externalApi","rolle","navn"]} }"""
        );
        setUp(
            app.Mock<IExternalApiService>()
                .Setup(api =>
                    api.GetExternalApiData(
                        "rolle",
                        It.IsAny<InstanceIdentifier>(),
                        It.IsAny<Dictionary<string, string>>()
                    )
                )
        );
        return app;
    }

    private static PrintTestApp WithFailingDataList(Exception exception)
    {
        PrintTestApp app = new PrintTestApp().WithPage(
            "Side1",
            """{"id":"liste","type":"List","dataListId":"biler","tableHeaders":{"merke":"Merke"} }"""
        );
        app.Mock<IDataListsService>()
            .Setup(lists => lists.GetDataList("biler", "nb", It.IsAny<Dictionary<string, string>>()))
            .ThrowsAsync(exception);
        return app;
    }
}
