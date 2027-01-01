using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.Pdf;

/// <summary>
/// Generates PDFs without a browser: the app works out the content, and the PDF service lays it out with Typst.
/// </summary>
internal sealed class TypstPdfService(
    PdfDocumentBuilder documents,
    PrintImages images,
    IHttpClientFactory httpClients,
    IOptionsMonitor<PlatformSettings> platformSettings,
    IOptions<GeneralSettings> generalSettings,
    ILogger<TypstPdfService> logger,
    Telemetry? telemetry = null
) : IPdfService
{
    /// <summary>The configuration key that chooses this service when it is "Typst".</summary>
    internal const string RendererKey = "PdfGeneratorSettings:Renderer";

    public static bool IsChosen(IConfiguration configuration) => configuration[RendererKey] == "Typst";

    /// <inheritdoc/>
    public async Task<byte[]> GeneratePdf(
        Instance instance,
        string taskId,
        string language,
        List<string>? autoGeneratePdfForTaskIds = null,
        bool isPreview = false,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        await Generate(
            instance,
            taskId,
            autoGeneratePdfForTaskIds,
            subformEntry: null,
            language,
            isPreview,
            authenticationMethod,
            cancellationToken
        );

    /// <inheritdoc/>
    public async Task<byte[]> GenerateSubformPdf(
        Instance instance,
        string taskId,
        SubformPdfContext subformPdfContext,
        string language,
        bool isPreview = false,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    ) =>
        await Generate(
            instance,
            taskId,
            coveredTaskIds: null,
            subformPdfContext,
            language,
            isPreview,
            authenticationMethod,
            cancellationToken
        );

    private async Task<byte[]> Generate(
        Instance instance,
        string taskId,
        List<string>? coveredTaskIds,
        SubformPdfContext? subformEntry,
        string language,
        bool isPreview,
        StorageAuthenticationMethod? authenticationMethod,
        CancellationToken cancellationToken
    )
    {
        using Activity? activity = telemetry?.StartGeneratePdfActivity(instance, taskId);
        PdfDocument document;
        IReadOnlyCollection<string> customComponents;
        using (telemetry?.StartBuildPdfDocumentActivity())
        {
            (document, customComponents) = await documents.Build(
                instance,
                taskId,
                coveredTaskIds,
                subformEntry,
                language,
                isPreview,
                authenticationMethod
            );
        }

        activity?.SetTag(Telemetry.InternalLabels.PdfUnprintedComponentsCount, customComponents.Count);
        foreach (string componentId in customComponents)
        {
            logger.LogWarning(
                "The PDF leaves out component {altinn.layout.component.id}, since it is of type Custom",
                componentId
            );
        }

        return await Print(document, instance, cancellationToken);
    }

    private async Task<byte[]> Print(PdfDocument document, Instance instance, CancellationToken cancellationToken)
    {
        using Activity? activity = telemetry?.StartGeneratePdfClientActivity();
        using HttpClient client = httpClients.CreateClient(nameof(TypstPdfService));
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            platformSettings.CurrentValue.ApiPdf2Endpoint,
            new
            {
                AppUrl = generalSettings.Value.FormattedExternalAppBaseUrl(new AppIdentifier(instance)),
                Document = document,
            },
            PdfDocument.JsonOptions,
            cancellationToken
        );
        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }

        if (response.StatusCode is HttpStatusCode.FailedDependency)
        {
            await images.Forget();
        }

        string content = await response.Content.ReadAsStringAsync(cancellationToken);
        // The message is logged. The reasons for these say nothing of what the document says, but other answers can.
        string reason = response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.FailedDependency
            ? $": {JsonSerializer.Deserialize<ProblemDetails>(content, JsonSerializerOptions.Web)?.Detail}"
            : "";
        var exception = new PdfGenerationException($"The PDF service answered {(int)response.StatusCode}{reason}")
        {
            // The service refuses the document itself, and gets the same one each time
            IsPermanent = response.StatusCode is HttpStatusCode.UnprocessableEntity,
        };
        exception.Data.Add("responseContent", content);
        throw exception;
    }
}
