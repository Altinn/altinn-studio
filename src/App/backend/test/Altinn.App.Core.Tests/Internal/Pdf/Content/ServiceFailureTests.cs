using System.Net;
using System.Text;
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Features.Maskinporten.Exceptions;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Features.Payment;
using Altinn.App.Core.Features.Payment.Models;
using Altinn.App.Core.Features.Payment.Services;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Moq;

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
        ["payment"] = cause => WithFailingPayment(cause),
        ["options"] = WithFailingOptions,
        ["data list"] = WithFailingDataList,
    };

    private static readonly string[] _ofTheApp = ["payment", "options", "data list"];

    public static TheoryData<string, int?> PassingFailures => Combine<int?>(_ofTheApp, [null, 400, 404, 503]);

    public static TheoryData<string, int> PlatformFailures => Combine(_ofTheApp, [401, 403, 404, 503]);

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
