using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using Altinn.Codelists.Posten;
using Microsoft.Extensions.DependencyInjection;
using RichardSzalay.MockHttp;

namespace Altinn.Codelists.Tests.Posten.Clients;

/// <summary>
/// Answers requests for Posten's postal code register with a recorded copy of it, postnummerregister-ansi.txt in this
/// folder. The copy is the start of the real register, in its ISO-8859-1 encoding with CRLF line endings. To update it:
/// 1. `wget https://www.bring.no/postnummerregister-ansi.txt`
/// 2. `sed -i '10,5060 d' postnummerregister-ansi.txt`
/// </summary>
internal static class PostenFixture
{
    private static readonly string _registerFile = Path.Join(SourceDirectory(), "postnummerregister-ansi.txt");

    public static IServiceCollection AnswerWithRecordedRegister(this IServiceCollection services) =>
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(CreateHandler));

    private static HttpMessageHandler CreateHandler()
    {
        var handler = new MockHttpMessageHandler();
        handler
            .When(HttpMethod.Get, $"{PostenSettings.DefaultBaseUrl}{PostenSettings.DefaultPath}")
            .Respond(_ =>
            {
                var content = new ByteArrayContent(File.ReadAllBytes(_registerFile));
                content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain; charset=iso-8859-1");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });
        return handler;
    }

    private static string SourceDirectory([CallerFilePath] string filePath = "") =>
        Path.GetDirectoryName(filePath) ?? throw new InvalidOperationException("No source directory");
}
