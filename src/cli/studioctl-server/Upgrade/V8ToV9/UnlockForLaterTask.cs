using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>Adding a task to the binding would also change validation and finalization. Leave that choice to the app developer.</summary>
internal sealed class UnlockForLaterTask : IMigration
{
    public string Id => "csharp.unlockForLaterTask";
    public string Name => "Forms unlocked for another task";
    public string CleanMessage => "No task-start unlocks need a binding decision";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Reads(V8Code.Files);
        var metadata = migration.Reads(FormsAppFiles.Metadata);
        var process = migration.Reads(FormsAppFiles.Process);
        migration.Runs(run =>
        {
            if (run.Read(metadata) is not { } file || run.Read(process) is not { } flow)
                return;
            var v8 = new V8ApplicationMetadataParser(file.Document);
            var v9 = new V9ApplicationMetadataParser(file.Document);
            var bpmn = new V8ProcessParser(flow.Document);
            var tasks = flow
                .Document.Tasks.Select(entry => bpmn.TryParse(entry, out var task, out _) ? task : null)
                .OfType<V8ProcessTask>()
                .ToLookup(t => t.Id);
            var matches = Find(run.Read(code), "Altinn.App.Core.Features.IProcessTaskStart", "Start")
                .Select(Match)
                .OfType<Unlock>();
            foreach (var group in matches.GroupBy(match => match.Id))
            {
                if (
                    group.ToList() is not [var unlock]
                    || tasks[unlock.Task].ToList() is not [var target]
                    || v8.FindDataType(unlock.Id) is not { } entry
                    || v9.HasTaskIds(entry)
                    || !v8.TryParse(entry, out var data, out _)
                    || data.TaskId is null
                    || data.TaskId == unlock.Task
                )
                    continue;
                var task = target.TaskType is null ? $"task {target.Id}" : $"{target.TaskType} task {target.Id}";
                var pdf =
                    data.EnablePdfCreation == true && !string.IsNullOrWhiteSpace(data.ClassRef)
                        ? " and creates a PDF of it when the task ends"
                        : "";
                var line =
                    (unlock.Hook.Body.Syntax.Parent ?? unlock.Hook.Body.Syntax)
                        .GetLocation()
                        .GetLineSpan()
                        .StartLinePosition.Line + 1;
                var path = unlock.Hook.File.Path;
                run.Report(
                    Finding.Manual(
                        "csharp.hooks.laterTask",
                        $"{path}:{line}: in v8 this hook unlocked data type {data.Id} when {task} "
                            + "started, so that it could be changed there. v9 refuses changes to a data type outside its taskIds: to "
                            + $"keep it editable there, add {target.Id} to its taskIds in {file.Path}. "
                            + $"This also validates and finalizes it in that task{pdf}. "
                            + "With autoCreate, v9 creates missing data when the task starts. If editing is unnecessary, delete the handler.",
                        [new Evidence(path, line, data.Id)]
                    )
                );
            }
        });
    }

    private sealed record Unlock(RemovableHook Hook, string Id, string Task);

    private static Unlock? Match(RemovableHook hook)
    {
        if (
            hook.Method.Parameters is not [var taskId, var instance, ..]
            || hook.Helper is not { Parameters: [var input] } helper
            || hook.Body.Operations
                is not [ISwitchOperation { Value: IParameterReferenceOperation key, Cases: [var branch] }]
            || !Same(key.Parameter, taskId)
            || branch.Clauses
                is not [
                    ISingleValueCaseClauseOperation { Value: ILiteralOperation { ConstantValue.Value: string task } },
                ]
            || branch.Body
                is not [
                    IExpressionStatementOperation
                    {
                        Operation: IAwaitOperation { Operation: IInvocationOperation call }
                    },
                    IBranchOperation { BranchKind: BranchKind.Break },
                ]
            || !Same(call.TargetMethod, helper)
            || call.Arguments is not [{ Value: IParameterReferenceOperation argument }]
            || !Same(argument.Parameter, instance)
            || hook.HelperBody?.Operations
                is not [
                    IVariableDeclarationGroupOperation { Declarations: [{ Declarators: [var elements] }] },
                    IForEachLoopOperation loop,
                ]
            || Selection(elements.Initializer?.Value, "Where")
                is not
                (IParameterReferenceOperation source, ILiteralOperation { ConstantValue.Value: string id })
            || !Same(source.Parameter, input)
            || Unwrap(loop.Collection) is not ILocalReferenceOperation collection
            || !Same(collection.Local, elements.Symbol)
            || loop.LoopControlVariable is not IVariableDeclaratorOperation element
        )
            return null;

        var statement = loop.Body is IBlockOperation { Operations: [var single] } ? single : loop.Body;
        if (
            statement
                is not IExpressionStatementOperation
                {
                    Operation: IAwaitOperation { Operation: IInvocationOperation unlock }
                }
            || unlock.TargetMethod.Name != "UnlockDataElement"
            || !LibraryMember(unlock.TargetMethod, DataClient)
            || Unwrap(unlock.Instance) is not IFieldReferenceOperation { Instance: IInstanceReferenceOperation }
            || !unlock.Arguments.All(a => IsUnlockArgument(a, input, element.Symbol))
        )
            return null;
        return new(hook, id, task);
    }

    private static bool IsUnlockArgument(IArgumentOperation argument, IParameterSymbol input, ILocalSymbol element) =>
        argument.Parameter?.Name switch
        {
            "instanceIdentifier" => Unwrap(argument.Value)
                is IObjectCreationOperation
                {
                    Constructor: var ctor,
                    Initializer: null,
                    Arguments: [{ Value: IParameterReferenceOperation instance }]
                }
                && LibraryMember(ctor, Identifier)
                && Same(instance.Parameter, input),
            "dataGuid" => Unwrap(argument.Value)
                is IInvocationOperation
                {
                    TargetMethod.Name: "Parse",
                    TargetMethod.ContainingType: var guid,
                    Arguments: [
                        {
                            Value: IPropertyReferenceOperation
                            {
                                Property.Name: "Id",
                                Instance: ILocalReferenceOperation item
                            }
                        },
                    ]
                }
                && guid.ToDisplayString() == "System.Guid"
                && Same(item.Local, element),
            _ => argument.ArgumentKind == ArgumentKind.DefaultValue,
        };
}
