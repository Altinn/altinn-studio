using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration.ProcessHooks;

/// <summary>
/// Changes v8 did not save to the original form, either because a return skipped the write or the code wrote to
/// another element. The read and write may each be in a helper.
/// </summary>
internal static class OtherElementWrites
{
    private static readonly HashSet<string> _formWrites = ["UpdateData", "UpdateFormData"];

    private sealed record FormRead(ILocalSymbol Model, string? DataType, int End);

    private sealed record FormWrite(ILocalSymbol Model, string? DataType, SyntaxNode Syntax);

    /// <summary>Reports each such write in <paramref name="rewrite"/>'s method with a to-do.</summary>
    /// <param name="rewrites">The rewrites of every method the transition reaches, after the helpers got the mutator.</param>
    public static void Plan(MethodRewrite rewrite, IReadOnlyDictionary<IMethodSymbol, MethodRewrite> rewrites)
    {
        var body = rewrite.Body.Operation;
        var reads = new List<FormRead>();
        var writes = new List<FormWrite>();
        foreach (var read in rewrite.MovedReads.Where(IsFormRead))
        {
            if (ReadSemantics.Variable(read.Invocation) is { } model)
            {
                reads.Add(new FormRead(model, DataTypeOf(read), read.Syntax.Span.End));
            }
        }

        foreach (var call in body.DescendantsAndSelf().OfType<IInvocationOperation>())
        {
            if (
                StorageClientCall.From(call) is { } write
                && IsFormWrite(write)
                && Local(ReadSemantics.Model(write)) is { } own
            )
            {
                // A write back that the rewrite removes counts too: in v8 it saved the changes as the others did.
                writes.Add(new FormWrite(own, DataTypeOf(write), call.Syntax));
                continue;
            }

            var callee = (call.TargetMethod.ReducedFrom ?? call.TargetMethod).OriginalDefinition;
            if (!rewrites.TryGetValue(callee, out var helper) || helper == rewrite)
            {
                continue;
            }

            if (ReturnedForm(helper) is { } read && ReadSemantics.Variable(call) is { } result)
            {
                reads.Add(new FormRead(result, DataTypeOf(read, call), call.Syntax.Span.End));
            }

            if (WrittenForm(helper) is var (model, form) && Local(Argument(call, model)) is { } written)
            {
                writes.Add(new FormWrite(written, DataTypeOf(form, call), call.Syntax));
            }
        }

        foreach (var write in writes)
        {
            var read = reads.LastOrDefault(read =>
                SymbolEqualityComparer.Default.Equals(read.Model, write.Model) && read.End <= write.Syntax.SpanStart
            );
            if (read is null || ReadSemantics.Writes(body, write.Model).Count() != 1)
            {
                continue;
            }

            var changes = ReadSemantics
                .References(body, write.Model)
                .Where(reference =>
                    reference.Syntax.SpanStart > read.End
                    && reference.Syntax.SpanStart < write.Syntax.SpanStart
                    && ReadSemantics.IsAssignment(reference)
                )
                .ToList();
            if (changes.Count == 0)
            {
                continue;
            }

            if (
                writes.Count(other => SymbolEqualityComparer.Default.Equals(other.Model, write.Model)) == 1
                && SkippedWrite(changes, write.Syntax) is { } exit
            )
            {
                rewrite.MovedTodo(
                    exit,
                    $"This return skips the write of {write.Model.Name}. v9 saves changes made to {write.Model.Name} "
                        + "before the return. To keep the v8 behavior, change a copy and save it only on the original write path."
                );
            }

            if (read.DataType is null || write.DataType is null)
            {
                continue;
            }

            // A write to the element it was read from after the changes saves them there in v8 too.
            var lastChange = changes.Max(static change => change.Syntax.SpanStart);
            if (
                writes.Any(other =>
                    SymbolEqualityComparer.Default.Equals(other.Model, write.Model)
                    && other.DataType == read.DataType
                    && other.Syntax.SpanStart > lastChange
                )
            )
            {
                continue;
            }

            rewrite.MovedTodo(
                write.Syntax,
                $"{write.Model.Name} is read from {read.DataType}, changed and written to {write.DataType}. v8 saved the "
                    + $"changes in {write.DataType} only; v9 saves them in {read.DataType} too, since "
                    + $"{rewrite.Mutator}.GetFormData returns the model the transition saves. To keep {read.DataType} as it "
                    + $"was, change a copy of {write.Model.Name}."
            );
        }
    }

    // The assignment must run on the path to the return, and the write must follow in an enclosing block.
    private static ReturnStatementSyntax? SkippedWrite(IEnumerable<IOperation> changes, SyntaxNode write)
    {
        if (write.FirstAncestorOrSelf<StatementSyntax>()?.Parent is not BlockSyntax block)
        {
            return null;
        }

        foreach (var change in changes)
        {
            if (
                change.Syntax.FirstAncestorOrSelf<ExpressionStatementSyntax>()
                    is not { Parent: BlockSyntax scope } assignment
                || !block.Span.Contains(scope.Span)
                || ReadSemantics.InLambda(change.Syntax)
            )
            {
                continue;
            }

            foreach (var guard in scope.Statements.OfType<IfStatementSyntax>())
            {
                if (guard.SpanStart < assignment.Span.End || guard.Span.End > write.SpanStart)
                {
                    continue;
                }

                var statement = guard.Statement is BlockSyntax { Statements: [var only] } ? only : guard.Statement;
                if (statement is ReturnStatementSyntax { Expression: null } exit)
                {
                    return exit;
                }
            }
        }

        return null;
    }

    private static bool IsFormRead(StorageClientCall call) =>
        call.Client == StorageClient.Data && call.Name == "GetFormData";

    private static bool IsFormWrite(StorageClientCall call) =>
        call.Client == StorageClient.Data && _formWrites.Contains(call.Name);

    private static StorageClientCall? ReturnedForm(MethodRewrite helper)
    {
        if (helper.MovedReads.Where(IsFormRead).ToList() is not [var read])
        {
            return null;
        }

        var model = ReadSemantics.Variable(read.Invocation);
        var returned = helper
            .Body.Operation.DescendantsAndSelf()
            .OfType<IReturnOperation>()
            .Select(static result => result.ReturnedValue)
            .OfType<IOperation>()
            .Select(Returned)
            .Any(value =>
                value == read.Invocation
                || model is not null
                    && value is ILocalReferenceOperation local
                    && SymbolEqualityComparer.Default.Equals(local.Local, model)
            );
        return returned ? read : null;
    }

    private static (IParameterSymbol Model, StorageClientCall Write)? WrittenForm(MethodRewrite helper)
    {
        if (
            helper
                .Body.Operation.DescendantsAndSelf()
                .OfType<IInvocationOperation>()
                .Select(StorageClientCall.From)
                .OfType<StorageClientCall>()
                .Where(IsFormWrite)
                .ToList()
                is [var write]
            && ReadSemantics.Model(write) is { } model
            && ReadSemantics.Unwrapped(model) is IParameterReferenceOperation written
        )
        {
            return (written.Parameter, write);
        }

        return null;
    }

    /// <summary>The value a return gives, under <c>await</c>, casts and the left side of <c>??</c>.</summary>
    private static IOperation Returned(IOperation value)
    {
        while (true)
        {
            switch (value)
            {
                case IAwaitOperation awaited:
                    value = awaited.Operation;
                    continue;
                case IConversionOperation conversion:
                    value = conversion.Operand;
                    continue;
                case IParenthesizedOperation parenthesized:
                    value = parenthesized.Operand;
                    continue;
                case ICoalesceOperation coalesce:
                    value = coalesce.Value;
                    continue;
                default:
                    return value;
            }
        }
    }

    private static string? DataTypeOf(StorageClientCall call, IInvocationOperation? helper = null)
    {
        var operand = DataTypeOperand(call);
        if (helper is not null && operand is IParameterReferenceOperation parameter)
        {
            operand = Argument(helper, parameter.Parameter);
        }

        return operand?.ConstantValue is { HasValue: true, Value: string dataType } ? dataType : null;
    }

    /// <summary>What the lookup of the call's element compares <c>DataType</c> with.</summary>
    private static IOperation? DataTypeOperand(StorageClientCall call) =>
        StorageCallRewriter.Element(call) is { } element
            ? StorageCallRewriter.LookedUpBy(element).Select(ReadSemantics.Unwrapped).FirstOrDefault()
            : null;

    private static IOperation? Argument(IInvocationOperation call, IParameterSymbol parameter) =>
        call.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == parameter.Ordinal)?.Value;

    private static ILocalSymbol? Local(IOperation? operation) =>
        operation is not null && ReadSemantics.Unwrapped(operation) is ILocalReferenceOperation local
            ? local.Local
            : null;
}
