namespace Altinn.App.Analyzers;

/// <summary>
/// Generate IFormDataWrapper implementations for classes in models/*.cs in the app.
/// </summary>
[Generator]
public class FormDataWrapperGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var isAltinnApp = context.AnalyzerConfigOptionsProvider.Select(static (provider, _) => provider.IsAltinnApp());

        var rootClasses = context
            .AdditionalTextsProvider.Where(FormDataWrapperUtils.IsApplicationMetadataFile)
            .Combine(isAltinnApp)
            .Where(static tuple => tuple.Right)
            .Select(static (tuple, _) => tuple.Left)
            .SelectMany(ExtractRootClassesFromAppMetadata);

        var modelPathNodesProvider = rootClasses.Combine(context.CompilationProvider).Select(CreateNodeTree);

        context.RegisterSourceOutput(modelPathNodesProvider, GenerateFromNode);
    }

    private static IEnumerable<string> ExtractRootClassesFromAppMetadata(
        AdditionalText additionalText,
        CancellationToken cancellationToken
    )
    {
        var result = FormDataWrapperUtils.ParseModelClassOrDiagnostic(additionalText, cancellationToken);
        // Several data types can use the same class
        return result.Select(t => t.classFullName).Distinct();
    }

    private static ModelPathNode? CreateNodeTree((string, Compilation) tuple, CancellationToken cancellationToken)
    {
        var (classFullName, compilation) = tuple;

        return FormDataWrapperUtils.CreateRootSymbolNode(classFullName, compilation, []);
    }

    private static void GenerateFromNode(SourceProductionContext context, ModelPathNode? node)
    {
        if (node is null)
        {
            return;
        }
        var sourceText = SourceTextGenerator.SourceTextGenerator.GenerateSourceText(node);
        // The generator fails for the whole app if two files get the same name, so use the name of the generated class.
        context.AddSource($"{node.Name}FormDataWrapper.g.cs", sourceText);
    }
}
