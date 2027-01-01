using System.Text.Json;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Tests.LayoutExpressions.CommonTests;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;

/// <summary>Answers what a shared test says that the app would.</summary>
internal sealed class PresentationForTest(
    ExpressionTestCaseRoot test,
    Instance instance,
    Func<ComponentContext, Task<string?>> getDisplayValue
) : IPresentationDataSources
{
    public Task<IReadOnlyDictionary<string, string>?> GetCodeList(string optionsId, ComponentContext context) =>
        Task.FromResult<IReadOnlyDictionary<string, string>?>(
            test.CodeLists.GetValueOrDefault(optionsId)?.ToDictionary(item => item.Value.ToString(), item => item.Label)
        );

    public Task<JsonElement?> GetExternalApiData(string externalApiId) =>
        Task.FromResult<JsonElement?>(
            test.ExternalApis.Data.TryGetValue(externalApiId, out JsonElement data) ? data : null
        );

    public Task<IReadOnlyDictionary<string, bool>> GetPermissions()
    {
        Dictionary<string, bool> permissions = new(test.Permissions?.Actions ?? []);
        permissions["read"] = test.Permissions?.Read is true;
        permissions["write"] = test.Permissions?.Write is true;
        return Task.FromResult<IReadOnlyDictionary<string, bool>>(permissions);
    }

    public Task<int> CountDataElements(string dataTypeId) =>
        Task.FromResult(instance.Data.Count(element => element.DataType == dataTypeId));

    public Task<string?> GetInstanceOwnerName() => Task.FromResult<string?>(null);

    public Task<string?> GetDisplayValue(ComponentContext component) => getDisplayValue(component);
}
