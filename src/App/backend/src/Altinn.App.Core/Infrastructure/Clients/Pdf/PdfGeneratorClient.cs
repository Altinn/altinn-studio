using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Models.Pdf;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry.Context.Propagation;

namespace Altinn.App.Core.Infrastructure.Clients.Pdf;

/// <summary>
/// Implementation of the <see cref="IPdfGeneratorClient"/> interface using a HttpClient to send
/// requests to the PDF Generator service.
/// </summary>
internal sealed class PdfGeneratorClient : IPdfGeneratorClient
{
    /// <summary>
    /// The browser that renders the PDF sends this cookie with every request to the app, whichever frontend it loads.
    /// </summary>
    internal const string RenderCookieName = "altinn-pdf-render";

    private static readonly TextMapPropagator _w3cPropagator = new TraceContextPropagator();

    private static readonly JsonSerializerOptions _jsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly ILogger<PdfGeneratorClient> _logger;
    private readonly HttpClient _httpClient;
    private readonly PdfGeneratorSettings _pdfGeneratorSettings;
    private readonly PlatformSettings _platformSettings;
    private readonly Func<AuthenticationMethod, CancellationToken, Task<string>> _getAccessToken;
    private readonly Telemetry? _telemetry;

    private readonly AuthenticationMethod _defaultAuthenticationMethod = StorageAuthenticationMethod.CurrentUser();

    /// <summary>
    /// Initializes a new instance of the <see cref="PdfGeneratorClient"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="httpClient">The HttpClient to use in communication with the PDF generator service.</param>
    /// <param name="pdfGeneratorSettings">
    /// All generic settings needed for communication with the PDF generator service.
    /// </param>
    /// <param name="platformSettings">Links to platform services</param>
    /// <param name="authenticationTokenResolver">Provides access tokens for storage authentication methods.</param>
    /// <param name="telemetry">Telemetry service</param>
    public PdfGeneratorClient(
        ILogger<PdfGeneratorClient> logger,
        HttpClient httpClient,
        IOptions<PdfGeneratorSettings> pdfGeneratorSettings,
        IOptionsMonitor<PlatformSettings> platformSettings,
        IAuthenticationTokenResolver authenticationTokenResolver,
        Telemetry? telemetry = null
    )
        : this(
            logger,
            httpClient,
            pdfGeneratorSettings,
            platformSettings,
            async (authenticationMethod, cancellationToken) =>
                await authenticationTokenResolver.GetAccessToken(authenticationMethod, cancellationToken),
            telemetry
        ) { }

    private PdfGeneratorClient(
        ILogger<PdfGeneratorClient> logger,
        HttpClient httpClient,
        IOptions<PdfGeneratorSettings> pdfGeneratorSettings,
        IOptionsMonitor<PlatformSettings> platformSettings,
        Func<AuthenticationMethod, CancellationToken, Task<string>> getAccessToken,
        Telemetry? telemetry
    )
    {
        _logger = logger;
        _httpClient = httpClient;
        _pdfGeneratorSettings = pdfGeneratorSettings.Value;
        _platformSettings = platformSettings.CurrentValue;
        _getAccessToken = getAccessToken;
        _telemetry = telemetry;
    }

    /// <inheritdoc/>
    public async Task<byte[]> GeneratePdf(Uri uri, CancellationToken cancellationToken)
    {
        return await GeneratePdf(uri, null, null, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<byte[]> GeneratePdf(Uri uri, string? footerContent, CancellationToken cancellationToken)
    {
        return await GeneratePdf(uri, footerContent, null, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<byte[]> GeneratePdf(
        Uri uri,
        string? footerContent,
        StorageAuthenticationMethod? authenticationMethod,
        CancellationToken cancellationToken
    )
    {
        using var activity = _telemetry?.StartGeneratePdfClientActivity();

        bool hasWaitForSelector = !string.IsNullOrWhiteSpace(_pdfGeneratorSettings.WaitForSelector);
        PdfGeneratorRequest generatorRequest = new()
        {
            Url = uri.AbsoluteUri,
            WaitFor = hasWaitForSelector ? _pdfGeneratorSettings.WaitForSelector : _pdfGeneratorSettings.WaitForTime,
            Options =
            {
                HeaderTemplate = "<div/>",
                FooterTemplate = footerContent ?? "<div/>",
                DisplayHeaderFooter = footerContent != null,
            },
        };

        if (Activity.Current is { } propagateActivity)
        {
            // We want the frontend to attach the current trace context to requests
            // when making downstream requests back to the app backend.
            // This makes it easier to debug issues (such as slow backend requests during PDF generation).
            // The frontend expects to see the "traceparent" and "tracestate" values as cookies (as they are easily propagated).
            // It will then pass them back to the backend in the "traceparent" and "tracestate" headers as per W3C spec.
            _w3cPropagator.Inject(
                new PropagationContext(propagateActivity.Context, default),
                generatorRequest.Cookies,
                (c, k, v) =>
                {
                    if (k != "traceparent" && k != "tracestate")
                        _logger.LogWarning("Unexpected key '{Key}' when propagating trace context (expected W3C)", k);

                    c.Add(
                        new PdfGeneratorCookieOptions
                        {
                            Name = $"altinn-telemetry-{k}",
                            Value = v,
                            Domain = uri.Host,
                        }
                    );
                }
            );
        }

        string tokenValue = await _getAccessToken(
            authenticationMethod ?? _defaultAuthenticationMethod,
            cancellationToken
        );
        generatorRequest.Cookies.Add(new PdfGeneratorCookieOptions { Value = tokenValue, Domain = uri.Host });
        generatorRequest.Cookies.Add(
            new PdfGeneratorCookieOptions
            {
                Name = RenderCookieName,
                Value = "true",
                Domain = uri.Host,
            }
        );

        string requestContent = JsonSerializer.Serialize(generatorRequest, _jsonSerializerOptions);
        using StringContent stringContent = new(requestContent, Encoding.UTF8, "application/json");
        using HttpResponseMessage httpResponseMessage = await _httpClient.PostAsync(
            _platformSettings.ApiPdf2Endpoint,
            stringContent,
            cancellationToken
        );

        if (!httpResponseMessage.IsSuccessStatusCode)
        {
            // The diagnostic content is copied onto the exception, which outlives the response.
            var content = await httpResponseMessage.Content.ReadAsStringAsync(cancellationToken);
            var ex = new PdfGenerationException("Pdf generation failed");
            ex.Data.Add("responseContent", content);
            ex.Data.Add("responseStatusCode", httpResponseMessage.StatusCode.ToString());
            ex.Data.Add("responseReasonPhrase", httpResponseMessage.ReasonPhrase);

            throw ex;
        }

        return await httpResponseMessage.Content.ReadAsByteArrayAsync(cancellationToken);
    }
}
