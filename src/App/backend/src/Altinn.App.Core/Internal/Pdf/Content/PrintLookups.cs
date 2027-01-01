using System.Text.Json;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Expressions;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>What the app's expressions can look up in a PDF.</summary>
internal sealed class PrintLookups(PrintSources sources, AnswerReader answers) : IPresentationDataSources
{
    private readonly List<PrintScope> _scopes = [];

    /// <summary>The components whose answers are being read, since an answer can ask for itself.</summary>
    private readonly HashSet<ComponentContext> _asked = [];

    /// <summary>Lets expressions ask for the answers in the scope.</summary>
    public void Add(PrintScope scope) => _scopes.Add(scope);

    public Task<IReadOnlyDictionary<string, string>?> GetCodeList(string optionsId, ComponentContext context) =>
        sources.Options.GetCodeList(optionsId, context);

    public async Task<JsonElement?> GetExternalApiData(string externalApiId) =>
        await sources.ExternalApis.Get(externalApiId);

    public Task<IReadOnlyDictionary<string, bool>> GetPermissions() => sources.Rights.GetPermissions();

    public async Task<int> CountDataElements(string dataTypeId) =>
        (await sources.Rights.GetReadableElements()).Count(element => element.DataType == dataTypeId);

    public Task<string?> GetInstanceOwnerName() => sources.Instance.GetInstanceOwnerName();

    public async Task<string?> GetDisplayValue(ComponentContext context)
    {
        PrintScope scope = _scopes.First(scope =>
            scope.Folder == context.Component?.LayoutId
            && (scope.Entry is null || scope.Entry == context.DataElementIdentifier)
        );
        var component = new PlacedComponent(context, scope);
        if (!component.Type.HasAnswer)
        {
            return null;
        }

        if (!_asked.Add(context))
        {
            throw new ExpressionEvaluatorTypeErrorException(
                $"The answer in component {component.Component.Id} asks for itself"
            );
        }

        try
        {
            return (await answers.Read(component)).Text;
        }
        finally
        {
            _asked.Remove(context);
        }
    }
}
