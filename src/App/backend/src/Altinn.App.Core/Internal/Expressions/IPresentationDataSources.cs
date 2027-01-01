using System.Text.Json;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Expressions;

/// <summary>
/// What expressions can look up only where the app is shown to someone, as in a PDF. Validation and the removal of
/// hidden data do without it, so that they never depend on code lists and external APIs.
/// </summary>
internal interface IPresentationDataSources
{
    /// <summary>The label of each value in the code list, or null when the app has no such code list.</summary>
    Task<IReadOnlyDictionary<string, string>?> GetCodeList(string optionsId, ComponentContext context);

    /// <summary>What the external API answers, or null when it answers nothing.</summary>
    Task<JsonElement?> GetExternalApiData(string externalApiId);

    /// <summary>Whether the reader may do each of the actions in the current task.</summary>
    Task<IReadOnlyDictionary<string, bool>> GetPermissions();

    /// <summary>The number of data elements of the type that the reader may read.</summary>
    Task<int> CountDataElements(string dataTypeId);

    /// <summary>The name of the person or organization the instance belongs to.</summary>
    Task<string?> GetInstanceOwnerName();

    /// <summary>The answer in a visible component as a reader sees it, or null when its type has none.</summary>
    Task<string?> GetDisplayValue(ComponentContext component);
}
