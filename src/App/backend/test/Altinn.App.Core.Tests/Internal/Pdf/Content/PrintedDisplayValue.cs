using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Expressions;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>The display values that a PDF gives expressions, for the shared tests of them.</summary>
internal static class PrintedDisplayValue
{
    public static async Task<string?> Get(
        ComponentContext component,
        IReadOnlyDictionary<string, JsonElement> layouts,
        string language
    )
    {
        string folder = component.Component!.LayoutId;
        var resources = new Mock<IAppResources>(MockBehavior.Strict);
        resources.Setup(app => app.GetLayoutSettingsForFolder(folder)).Returns(new LayoutSettings());
        resources.Setup(app => app.GetLayoutsInFolder(folder)).Returns(JsonSerializer.Serialize(layouts));
        var layoutsOfApp = new PrintLayouts(resources.Object, new AppFilesAccessor(new AppFiles()));
        PrintScope scope = (
            await PrintScope.Create(folder, null, component.DataAccessor, resources.Object, layoutsOfApp)
        )!;

        return await PrintTestApp.CreateLookups(scope, language).GetDisplayValue(component);
    }
}
