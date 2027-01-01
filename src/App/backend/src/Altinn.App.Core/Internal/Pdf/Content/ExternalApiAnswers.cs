using System.Text.Json;
using Altinn.App.Core.Features.ExternalApi;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Asks each external API that a PDF shows something from, once. One that fails stops the PDF, since a text can say
/// something wrong without its answer.
/// </summary>
internal sealed class ExternalApiAnswers(Instance instance, IExternalApiService externalApis)
{
    private readonly Dictionary<string, JsonElement> _answers = new(StringComparer.Ordinal);

    public async Task<JsonElement> Get(string externalApiId)
    {
        if (!_answers.TryGetValue(externalApiId, out JsonElement answer))
        {
            answer = await Ask(externalApiId);
            _answers.Add(externalApiId, answer);
        }

        return answer;
    }

    private async Task<JsonElement> Ask(string externalApiId)
    {
        ExternalApiDataResult result;
        JsonElement answer;
        try
        {
            result = await externalApis.GetExternalApiData(externalApiId, new InstanceIdentifier(instance), []);
            answer = JsonSerializer.SerializeToElement(result.Data, JsonSerializerOptions.Web);
        }
        catch (Exception exception)
        {
            // Never for good, since the app's own client can throw anything
            throw new PdfGenerationException($"The external API {externalApiId} could not be read.", exception);
        }

        return result.WasExternalApiFound
            ? answer
            : throw new PdfGenerationException($"The app does not have the external API {externalApiId}.")
            {
                IsPermanent = true,
            };
    }
}
