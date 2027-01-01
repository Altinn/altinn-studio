using System.Text.Json;
using Altinn.App.Core.Internal.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Stops an app that prints with Typst from starting when its layouts have a setting that no PDF can be made with.
/// </summary>
internal sealed class PrintSettingsStartupCheck(IConfiguration configuration, IAppResources resources) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!TypstPdfService.IsChosen(configuration))
        {
            return Task.CompletedTask;
        }

        List<string> mistakes =
        [
            .. (resources.GetUiConfiguration()?.Folders.Keys ?? Enumerable.Empty<string>()).SelectMany(folder =>
                FindMistakes(folder, resources.GetLayoutsInFolder(folder))
            ),
        ];
        if (mistakes.Count > 0)
        {
            throw new ApplicationConfigException(
                "The app has settings that its PDFs cannot be made with:"
                    + Environment.NewLine
                    + string.Join(Environment.NewLine, mistakes.Select(mistake => "  - " + mistake))
            );
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static List<string> FindMistakes(string folder, string layouts)
    {
        using JsonDocument pages = JsonDocument.Parse(layouts, AppFileJson.DocumentOptions);
        return
        [
            .. from page in pages.RootElement.EnumerateObject()
            from component in page.Value.GetProperty("data").GetProperty("layout").EnumerateArray()
            let id = component.GetProperty("id").GetString()
            let type = component.GetProperty("type").GetString() ?? ""
            from mistake in ComponentSettings.FindMistakes(component, type)
            select $"ui/{folder}/layouts/{page.Name}.json, component '{id}' of type {type}: {mistake}",
        ];
    }
}
