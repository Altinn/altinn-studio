using System.Collections.Concurrent;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.App.Analyzers;

/// <summary>
/// Reports a <c>ValidationIssue</c> created with an object initializer that sets <c>Field</c> but not
/// <c>DataElementId</c>, or <c>RowIndexes</c> but not <c>ComponentId</c>, since validation then fails at runtime. A
/// component without a data element is allowed, and is in the layout of the task. <c>Field</c> without
/// <c>DataElementId</c> is not reported in a file with an <c>IFormDataValidator</c> or <c>IDataElementValidator</c>,
/// since validation sets the data element they validate.
/// </summary>
/// <remarks>
/// Only the initializer is checked, with one exception: an issue stored in a local is not reported when the same body
/// assigns the missing property on that local anywhere. Issues set up through helpers, copies or other variables are
/// not followed.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ValidationIssueDataElementAnalyzer : DiagnosticAnalyzer
{
    private const string DataElementId = "DataElementId";
    private const string ComponentId = "ComponentId";
    private const string RowIndexes = "RowIndexes";
    private const string Field = "Field";

    private static readonly string[] _locatingProperties = [Field, ComponentId, RowIndexes];

    private static readonly SymbolEqualityComparer _comparer = SymbolEqualityComparer.Default;

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [Diagnostics.Validation.IncompleteIssueLocation];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(startContext =>
        {
            if (!startContext.Options.AnalyzerConfigOptionsProvider.IsAltinnApp())
                return;

            var validationIssue = startContext.Compilation.GetTypeByMetadataName(
                "Altinn.App.Core.Models.Validation.ValidationIssue"
            );
            if (validationIssue is null)
                return;

            // Validation sets DataElementId on the issues of these validators, to the data element they validate
            var dataElementValidators = new[]
            {
                startContext.Compilation.GetTypeByMetadataName("Altinn.App.Core.Features.IFormDataValidator"),
                startContext.Compilation.GetTypeByMetadataName("Altinn.App.Core.Features.IDataElementValidator"),
            }
                .OfType<INamedTypeSymbol>()
                .ToImmutableArray();
            var filesWithDataElementValidators = new ConcurrentDictionary<SyntaxTree, bool>();

            startContext.RegisterOperationAction(
                context =>
                    Analyze(
                        context,
                        validationIssue,
                        tree =>
                            filesWithDataElementValidators.GetOrAdd(
                                tree,
                                _ =>
                                    DeclaresDataElementValidator(
                                        context.Operation.SemanticModel,
                                        tree,
                                        dataElementValidators
                                    )
                            )
                    ),
                OperationKind.ObjectCreation
            );
        });
    }

    private static void Analyze(
        OperationAnalysisContext context,
        INamedTypeSymbol validationIssue,
        Func<SyntaxTree, bool> declaresDataElementValidator
    )
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Initializer is not { } initializer || !_comparer.Equals(creation.Type, validationIssue))
            return;

        var set = new List<string>();
        var setsDataElementId = false;
        foreach (var member in initializer.Initializers)
        {
            if (
                member is not ISimpleAssignmentOperation { Target: IPropertyReferenceOperation property } assignment
                || assignment.Value.ConstantValue is { HasValue: true, Value: null }
            )
                continue;

            var name = property.Property.Name;
            if (name == DataElementId)
                setsDataElementId = true;
            else if (Array.IndexOf(_locatingProperties, name) >= 0)
                set.Add(name);
        }

        if (set.Contains(RowIndexes) && !set.Contains(ComponentId) && !SetsOnLocal(creation, ComponentId))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    Diagnostics.Validation.IncompleteIssueLocation,
                    creation.Syntax.GetLocation(),
                    RowIndexes,
                    ComponentId,
                    "RowIndexes are the rows of the component"
                )
            );
        }

        if (
            setsDataElementId
            || !set.Contains(Field)
            || SetsOnLocal(creation, DataElementId)
            || declaresDataElementValidator(creation.Syntax.SyntaxTree)
        )
            return;

        context.ReportDiagnostic(
            Diagnostic.Create(
                Diagnostics.Validation.IncompleteIssueLocation,
                creation.Syntax.GetLocation(),
                Field,
                DataElementId,
                "the field is in one data element of the instance"
            )
        );
    }

    /// <summary>
    /// Whether a type declared in the file implements one of the validators that validation sets DataElementId for.
    /// </summary>
    private static bool DeclaresDataElementValidator(
        SemanticModel? semanticModel,
        SyntaxTree tree,
        ImmutableArray<INamedTypeSymbol> dataElementValidators
    )
    {
        if (semanticModel is null || dataElementValidators.IsEmpty)
            return false;

        return tree.GetRoot()
            .DescendantNodes()
            .OfType<TypeDeclarationSyntax>()
            .Select(declaration => semanticModel.GetDeclaredSymbol(declaration))
            .Any(type =>
                type is not null
                && type.AllInterfaces.Any(i => dataElementValidators.Contains(i.OriginalDefinition, _comparer))
            );
    }

    /// <summary>
    /// Whether the issue is stored in a local that the enclosing body assigns the property on. Where in the body, and
    /// whether that code runs, is not checked.
    /// </summary>
    private static bool SetsOnLocal(IObjectCreationOperation creation, string propertyName)
    {
        var local = creation.Parent switch
        {
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } => declarator.Symbol,
            ISimpleAssignmentOperation { Target: ILocalReferenceOperation reference } => reference.Local,
            _ => null,
        };
        if (local is null)
            return false;

        IOperation body = creation;
        while (body.Parent is { } parent)
        {
            body = parent;
        }

        return body.Descendants()
            .OfType<IAssignmentOperation>()
            .Any(assignment =>
                assignment.Target
                    is IPropertyReferenceOperation { Instance: ILocalReferenceOperation reference } property
                && property.Property.Name == propertyName
                && _comparer.Equals(reference.Local, local)
            );
    }
}
