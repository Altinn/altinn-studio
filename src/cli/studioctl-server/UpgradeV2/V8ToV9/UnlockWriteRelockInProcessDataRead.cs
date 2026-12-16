using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// Removes the unlock, write and lock of the data element being read from an <c>IDataProcessor.ProcessDataRead</c>
/// implementation. A v8 app did that to save what it copied into the form while a task had the form locked, such as
/// the payment details on the payment receipt. v9 refuses all three while the workflow engine processes the instance,
/// which it does when it renders the payment receipt, so the read fails there.
/// </summary>
/// <remarks>
/// <para>
/// The match is these statements in a row, in a block of the method itself rather than of a lambda or local function:
/// <c>DataElement element = await dataClient.UnlockDataElement(…, dataId);</c>,
/// <c>await dataClient.Update(instance, element);</c>, one write,
/// <c>element = await dataClient.LockDataElement(…, dataId);</c> and
/// <c>await dataClient.Update(instance, element);</c> again. The write is
/// <c>await dataClient.UpdateData(form, …, dataId);</c> or
/// <c>await dataClient.UpdateFormData(instance, form, element);</c>, and <c>UpdateFormData</c> may be passed a
/// <c>typeof</c> expression instead of the form. Every call binds to <c>Altinn.App.Core.Internal.Data.IDataClient</c>,
/// and its arguments are matched by parameter name. <c>instance</c>, <c>dataId</c> and <c>data</c> are the method's
/// first three parameters, whatever their names; <c>dataId</c> may be cast, and the form is <c>data</c> or a pattern
/// variable on it, as <c>form</c> in <c>data is Model form</c>. Neither <c>dataId</c>, <c>data</c> nor the form
/// variable is written anywhere in the method, the element is used nowhere else, and the statements hold nothing but
/// the calls, their awaits and plain values, such as <c>appIdentifier.Org</c>, <c>typeof(Form)</c> or
/// <c>(Guid)dataId</c>, and no comment or preprocessor directive. A method with code excluded by a preprocessor
/// condition is skipped, since the compilation does not see that code. Anything else is left alone, without a message.
/// </para>
/// <para>
/// The instance identifier, <c>instanceGuid</c>, <c>org</c>, <c>app</c> and party id arguments are not checked: the
/// data element id identifies the element, and they only locate the instance it belongs to. <c>UpdateBinaryData</c>
/// is not matched: it was never seen, and v9 saving changes to the form itself says nothing about an arbitrary stream.
/// </para>
/// <para>
/// Removing the statements is safe because v9 still runs <c>ProcessDataRead</c> on every read of form data and returns
/// what it changes in the form to the caller, and saves the change itself where that is allowed: the data endpoint when
/// the instance is not being processed, the element is not locked and the data changed, and the form bootstrap when
/// the instance is not being processed and no PDF is being rendered, leaving out locked elements. What the method
/// copies into the form is still shown, but no longer saved. v9 still has these <c>IDataClient</c> members, so without
/// the rewrite the app compiles and fails at run time. The statements around the removed ones stay, also a block left
/// empty, which marks the spot the warning points at.
/// </para>
/// <para>
/// Each removal is reported at the line of the unlock in the file before the rewrite, so that two removals in one
/// file both point at the lines the user knows.
/// </para>
/// <para>
/// Seen in six production apps on library versions 8.7.2 to 8.12.7 in a survey from 2026-10-20 to 2026-10-22: three
/// copy the payment details into the form before the write, one writes the form unchanged, and two pass
/// <c>typeof(model)</c> as the data, which v8's serializer throws on after the element is already unlocked.
/// </para>
/// </remarks>
internal sealed class UnlockWriteRelockInProcessDataRead : IKnownScenario
{
    private const string DataProcessorName = "Altinn.App.Core.Features.IDataProcessor";
    private const string DataClientName = "Altinn.App.Core.Internal.Data.IDataClient";

    public ScenarioResult Apply(IReadOnlyList<CSharpSource> files)
    {
        var runs = files.SelectMany(FindRuns).ToList();
        if (runs.Count == 0)
            return ScenarioResult.Empty;

        var findings = runs.OrderBy(static run => run.File.Path.Value, StringComparer.Ordinal)
            .ThenBy(static run => run.Statements[0].SpanStart)
            .Select(static run =>
            {
                var line = run.Statements[0].GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                var message =
                    $"{run.File.Path}:{line}: removed the unlock, write and lock of the data element being read in ProcessDataRead. "
                    + "v9 refuses them while the workflow engine processes the instance, as when it renders the payment receipt. "
                    + "Changes the method makes to the form data are still shown, but no longer saved."
                    + (
                        run.WritesType
                            ? " The removed write passed a type instead of the data, so it failed in v8 too."
                            : ""
                    );
                return Finding.Warning(
                    "csharp.rewrite.removeReadSideEffects",
                    message,
                    [new Evidence(run.File.Path, line, "ProcessDataRead")]
                );
            })
            .ToArray();

        var rewrites = runs.GroupBy(static run => run.File)
            .ToDictionary(static group => group.Key.Path, static group => Remove(group.Key.Root, [.. group]));

        return new ScenarioResult(findings, rewrites);
    }

    private static IEnumerable<Run> FindRuns(CSharpSource file) =>
        file.Semantics is { } model
            ? file
                .Root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Select(declaration => Implementation.Of(file, model, declaration))
                .OfType<Implementation>()
                .SelectMany(static implementation => implementation.Runs())
            : [];

    private static CompilationUnitSyntax Remove(CompilationUnitSyntax root, IReadOnlyList<Run> runs) =>
        root.RemoveNodes(runs.SelectMany(static run => run.Statements), SyntaxRemoveOptions.KeepNoTrivia)
        ?? throw new InvalidOperationException("Failed to remove a run");

    /// <summary>
    /// A <c>ProcessDataRead</c> implementation, with the parameters the statements must refer to, taken by position.
    /// </summary>
    private sealed class Implementation(
        CSharpSource file,
        SemanticModel model,
        BlockSyntax body,
        IParameterSymbol instance,
        IParameterSymbol dataId,
        IParameterSymbol data
    )
    {
        public static Implementation? Of(
            CSharpSource source,
            SemanticModel semanticModel,
            MethodDeclarationSyntax declaration
        )
        {
            if (
                declaration.Body is not { } block
                || semanticModel.GetDeclaredSymbol(declaration)
                    is not { Parameters: [var first, var second, var third, ..] } method
                || !ImplementsProcessDataRead(method)
                || block
                    .DescendantTrivia(descendIntoTrivia: true)
                    .Any(static trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
            )
            {
                return null;
            }

            var implementation = new Implementation(source, semanticModel, block, first, second, third);
            return implementation.WritesItsArguments() ? null : implementation;
        }

        private bool WritesItsArguments() => IsWritten(dataId) || IsWritten(data);

        /// <summary>The runs in the blocks of the method itself, not of a lambda or local function in it.</summary>
        public IEnumerable<Run> Runs()
        {
            var blocks = body.DescendantNodesAndSelf(static node =>
                    node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                )
                .OfType<BlockSyntax>();
            foreach (var block in blocks)
            {
                var index = 0;
                while (index < block.Statements.Count)
                {
                    var run = MatchRun(block.Statements, index);
                    if (run is not null)
                        yield return run;

                    index += run?.Statements.Count ?? 1;
                }
            }
        }

        private Run? MatchRun(SyntaxList<StatementSyntax> statements, int start)
        {
            var calls = statements.Skip(start).Take(5).Select(AwaitedCall).ToList();
            if (
                calls is not [{ Declares: { } element } unlock, ..]
                || !IsDataClientCall(unlock.Call, "UnlockDataElement")
                || !Refers(Argument(unlock.Call, "dataGuid"), dataId)
                || !IsUpdate(calls.ElementAtOrDefault(1), element)
                || MatchWrite(calls.ElementAtOrDefault(2), element) is not { } written
                || !IsLock(calls.ElementAtOrDefault(3), element)
                || !IsUpdate(calls.ElementAtOrDefault(4), element)
            )
            {
                return null;
            }

            var run = calls.OfType<Awaited>().ToList();
            var span = TextSpan.FromBounds(run[0].Statement.SpanStart, run[^1].Statement.Span.End);
            if (
                (written.Form is { } form && IsWritten(form))
                || !References(element).All(name => span.Contains(name.Span))
                || run.Any(static call => call.DoesMore() || HasCommentOrDirective(call.Statement))
            )
            {
                return null;
            }

            return new Run(file, [.. run.Select(static call => call.Statement)], written.Form is null);
        }

        private Awaited? AwaitedCall(StatementSyntax statement) =>
            model.GetOperation(statement) switch
            {
                IExpressionStatementOperation
                {
                    Operation: IAwaitOperation { Operation: IInvocationOperation call } awaiting,
                } operation => new Awaited(statement, operation, call, Declares: null, Assigns: null, [awaiting, call]),
                IExpressionStatementOperation
                {
                    Operation: ISimpleAssignmentOperation
                    {
                        Target: ILocalReferenceOperation target,
                        Value: IAwaitOperation { Operation: IInvocationOperation call } awaiting,
                    } assignment,
                } operation => new Awaited(
                    statement,
                    operation,
                    call,
                    Declares: null,
                    Assigns: target.Local,
                    [assignment, awaiting, call]
                ),
                IVariableDeclarationGroupOperation
                {
                    Declarations: [
                        {
                            Declarators: [
                                {
                                    Initializer.Value: IAwaitOperation { Operation: IInvocationOperation call } awaiting
                                } declarator,
                            ],
                        },
                    ],
                } operation => new Awaited(
                    statement,
                    operation,
                    call,
                    Declares: declarator.Symbol,
                    Assigns: null,
                    [awaiting, call]
                ),
                _ => null,
            };

        private bool IsUpdate(Awaited? statement, ILocalSymbol element) =>
            statement is { Declares: null, Assigns: null }
            && IsDataClientCall(statement.Call, "Update")
            && Refers(Argument(statement.Call, "instance"), instance)
            && Refers(Argument(statement.Call, "dataElement"), element);

        private Write? MatchWrite(Awaited? statement, ILocalSymbol element)
        {
            if (statement is not { Declares: null, Assigns: null })
                return null;

            var serialized = Argument(statement.Call, "dataToSerialize");
            if (IsDataClientCall(statement.Call, "UpdateData"))
            {
                return Refers(Argument(statement.Call, "dataId"), dataId) && Form(serialized) is { } form
                    ? new Write(form)
                    : null;
            }

            if (
                !IsDataClientCall(statement.Call, "UpdateFormData")
                || !Refers(Argument(statement.Call, "instance"), instance)
                || !Refers(Argument(statement.Call, "dataElement"), element)
            )
            {
                return null;
            }

            if (Form(serialized) is { } written)
                return new Write(written);

            return WithoutConversions(serialized) is ITypeOfOperation ? new Write(Form: null) : null;
        }

        private bool IsLock(Awaited? statement, ILocalSymbol element) =>
            statement is not null
            && Equal(statement.Assigns, element)
            && IsDataClientCall(statement.Call, "LockDataElement")
            && Refers(Argument(statement.Call, "dataGuid"), dataId);

        private ISymbol? Form(IOperation? argument) =>
            WithoutConversions(argument) switch
            {
                IParameterReferenceOperation reference when Equal(reference.Parameter, data) => reference.Parameter,
                ILocalReferenceOperation reference when IsPatternOnData(reference.Local) => reference.Local,
                _ => null,
            };

        private bool IsPatternOnData(ILocalSymbol local) =>
            local.DeclaringSyntaxReferences is [var declaration]
            && declaration.GetSyntax()
                is SingleVariableDesignationSyntax
                {
                    Parent: DeclarationPatternSyntax { Parent: IsPatternExpressionSyntax pattern },
                }
            && Equal(model.GetSymbolInfo(pattern.Expression).Symbol, data);

        private bool IsWritten(ISymbol symbol) => References(symbol).Any(IsWrittenTo);

        private IEnumerable<IdentifierNameSyntax> References(ISymbol symbol) =>
            body.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(name =>
                    name.Identifier.ValueText == symbol.Name && Equal(model.GetSymbolInfo(name).Symbol, symbol)
                );

        private static bool ImplementsProcessDataRead(IMethodSymbol method) =>
            method
                .ContainingType.AllInterfaces.Where(static contract =>
                    contract.ToDisplayString() == DataProcessorName && AppLibrary.Declares(contract)
                )
                .SelectMany(static contract => contract.GetMembers("ProcessDataRead"))
                .Any(member => Equal(method.ContainingType.FindImplementationForInterfaceMember(member), method));

        private static bool IsDataClientCall(IInvocationOperation call, string name)
        {
            var method = call.TargetMethod.OriginalDefinition;
            return method.Name == name
                && method.ContainingType.ToDisplayString() == DataClientName
                && AppLibrary.Declares(method);
        }

        private static IOperation? Argument(IInvocationOperation call, string parameterName) =>
            call.Arguments.FirstOrDefault(argument => argument.Parameter?.Name == parameterName)?.Value;

        private static bool Refers(IOperation? operation, ISymbol symbol) =>
            WithoutConversions(operation) switch
            {
                IParameterReferenceOperation reference => Equal(reference.Parameter, symbol),
                ILocalReferenceOperation reference => Equal(reference.Local, symbol),
                _ => false,
            };

        private static IOperation? WithoutConversions(IOperation? operation)
        {
            while (operation is IConversionOperation { OperatorMethod: null } conversion)
                operation = conversion.Operand;

            return operation;
        }

        private static bool IsWrittenTo(ExpressionSyntax expression) =>
            expression.Parent switch
            {
                ParenthesizedExpressionSyntax parenthesized => IsWrittenTo(parenthesized),
                AssignmentExpressionSyntax assignment => assignment.Left == expression,
                ArgumentSyntax argument => argument.RefKindKeyword.Kind()
                    is SyntaxKind.RefKeyword
                        or SyntaxKind.OutKeyword
                    || (argument.Parent is TupleExpressionSyntax tuple && IsWrittenTo(tuple)),
                RefExpressionSyntax => true,
                { } parent => parent.Kind()
                    is SyntaxKind.PreIncrementExpression
                        or SyntaxKind.PreDecrementExpression
                        or SyntaxKind.PostIncrementExpression
                        or SyntaxKind.PostDecrementExpression,
                _ => false,
            };

        private static bool HasCommentOrDirective(StatementSyntax statement) =>
            statement
                .DescendantTrivia(descendIntoTrivia: true)
                .Any(static trivia =>
                    trivia.IsDirective
                    || trivia.Kind()
                        is SyntaxKind.SingleLineCommentTrivia
                            or SyntaxKind.MultiLineCommentTrivia
                            or SyntaxKind.SingleLineDocumentationCommentTrivia
                            or SyntaxKind.MultiLineDocumentationCommentTrivia
                );

        private static bool Equal(ISymbol? symbol, ISymbol? other) =>
            SymbolEqualityComparer.Default.Equals(symbol, other);
    }

    private sealed record Awaited(
        StatementSyntax Statement,
        IOperation Operation,
        IInvocationOperation Call,
        ILocalSymbol? Declares,
        ILocalSymbol? Assigns,
        IReadOnlyList<IOperation> Parts
    )
    {
        public bool DoesMore() =>
            Operation.DescendantsAndSelf().Any(operation => !IsPlain(operation) && !Parts.Contains(operation));

        private static bool IsPlain(IOperation operation) =>
            operation
                is IExpressionStatementOperation
                    or IVariableDeclarationGroupOperation
                    or IVariableDeclarationOperation
                    or IVariableDeclaratorOperation
                    or IVariableInitializerOperation
                    or IArgumentOperation
                    or ILocalReferenceOperation
                    or IParameterReferenceOperation
                    or IFieldReferenceOperation
                    or IInstanceReferenceOperation
                    or IPropertyReferenceOperation
                    or ILiteralOperation
                    or IDefaultValueOperation
                    or ITypeOfOperation
                    or IConversionOperation { OperatorMethod: null };
    }

    private sealed record Write(ISymbol? Form);

    private sealed record Run(CSharpSource File, IReadOnlyList<StatementSyntax> Statements, bool WritesType);
}
