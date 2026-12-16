using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration.ProcessHooks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.KnownScenarios;

/// <summary>
/// In tra/egenerklaering a task-start hook unlocks a previous task's form for the auditor.
/// Binding a type to another task also changes validation, creation and finalization there.
/// Even for a data task, only the app developer knows whether the old unlock warrants that change.
/// </summary>
internal sealed class UnlockForLaterTaskScenario : IKnownScenario
{
    private const string DataClientName = "Altinn.App.Core.Internal.Data.IDataClient";
    private const string InstanceIdentifierName = "Altinn.App.Core.Models.InstanceIdentifier";

    public MigrationResult Apply(CSharpSourceScanner scanner)
    {
        var files = scanner.Files.ToArray();
        var registrations = HookRegistrations.Find(files, [HookFamily.TaskStarting]);
        var unlocks = HookImplementation
            .Find(HookFamily.TaskStarting, files)
            .Select(hook => RemovableHook.Of(hook, files, registrations))
            .OfType<RemovableHook>()
            .Select(UnlockHook.Of)
            .OfType<UnlockHook>()
            .GroupBy(static unlock => unlock.DataType, StringComparer.Ordinal)
            .Where(static group => group.Count() == 1)
            .Select(static group => group.Single())
            .ToList();
        if (unlocks.Count == 0 || ApplicationMetadataText.Read(scanner.SourceDirectory) is not { } metadata)
        {
            return new MigrationResult();
        }

        var process = ProcessHookPortContext.Read(scanner.SourceDirectory);
        var reports = new List<UpgradeFinding>();
        foreach (
            var unlock in unlocks.OrderBy(static u => u.Path, StringComparer.Ordinal).ThenBy(static u => u.StartLine)
        )
        {
            if (!process.BpmnTaskIds.Contains(unlock.Task) || EarlierBinding(metadata, unlock) is not { } dataType)
            {
                continue;
            }

            var taskType = process.BpmnTaskTypes.GetValueOrDefault(unlock.Task);
            reports.Add(Report(unlock, HasPdfAtEachTask(dataType), taskType));
        }

        return new MigrationResult(reports);
    }

    private static UpgradeFinding Report(UnlockHook unlock, bool addsPdf, string? taskType)
    {
        var task = taskType is null ? $"task {unlock.Task}" : $"{taskType} task {unlock.Task}";
        var pdf = addsPdf ? " and creates a PDF of it when the task ends" : "";
        return UpgradeFinding.Manual(
            "csharp.hooks.laterTask",
            $"{unlock.Path}:{unlock.StartLine}: in v8 this hook unlocked data type {unlock.DataType} when {task} "
                + "started, so that it could be changed there. v9 refuses changes to a data type outside its taskIds: to "
                + $"keep it editable there, add {unlock.Task} to its taskIds in {ApplicationMetadataText.RelativePath}. "
                + $"This also validates and finalizes it in that task{pdf}. "
                + "With autoCreate, v9 creates missing data when the task starts. If editing is unnecessary, delete the handler.",
            [
                unlock
                    .Removable.Hook.File.At(unlock.Removable.Body.Parent ?? unlock.Removable.Body)
                    .Evidence(unlock.DataType),
            ]
        );
    }

    private sealed record UnlockHook(RemovableHook Removable, string DataType, string Task)
    {
        public string Path => Removable.Path;

        /// <summary>The line of <c>Start</c>, which the port keeps as the handler's method.</summary>
        public int StartLine => Removable.Hook.File.At(Removable.Body.Parent ?? Removable.Body).Line;

        public static UnlockHook? Of(RemovableHook removable)
        {
            var (hook, body, helper, model) = (removable.Hook, removable.Body, removable.Helper, removable.Model);
            if (
                hook.Method.Parameters is not [var taskId, var instance, ..]
                || helper is not { } called
                || Branch(body, model, taskId) is not var (task, statements)
            )
            {
                return null;
            }

            return HelperLoop(statements, called, model, instance, hook.Type) is { } dataType
                ? new UnlockHook(removable, dataType, task)
                : null;
        }

        /// <summary>
        /// The task and the statements of the one branch of <c>Start</c>: <c>switch (taskId) { case "T": …; break; }</c>
        /// without the <c>break</c>.
        /// </summary>
        private static (string Task, IReadOnlyList<StatementSyntax> Statements)? Branch(
            BlockSyntax body,
            SemanticModel model,
            IParameterSymbol taskId
        ) =>
            body.Statements switch
            {
                [
                    SwitchStatementSyntax
                    {
                        Sections: [
                            { Labels: [CaseSwitchLabelSyntax label], Statements: [.., BreakStatementSyntax] } section,
                        ],
                    } switchStatement,
                ] when Refers(model, switchStatement.Expression, taskId) && Text(label.Value) is { } task => (
                    task,
                    [.. section.Statements.Take(section.Statements.Count - 1)]
                ),
                _ => null,
            };

        /// <summary>
        /// The loop in <paramref name="helper"/>, when the branch is <c>await Helper(instance);</c> and the helper takes
        /// the instance as its one parameter.
        /// </summary>
        private static string? HelperLoop(
            IReadOnlyList<StatementSyntax> statements,
            (MethodDeclarationSyntax Declaration, BlockSyntax Body) helper,
            SemanticModel model,
            IParameterSymbol instance,
            INamedTypeSymbol type
        )
        {
            if (
                statements
                    is not [
                        ExpressionStatementSyntax
                        {
                            Expression: AwaitExpressionSyntax
                            {
                                Expression: InvocationExpressionSyntax { ArgumentList.Arguments: [var argument] } call
                            }
                        },
                    ]
                || !Refers(model, argument.Expression, instance)
                || model.GetDeclaredSymbol(helper.Declaration) is not { Parameters: [_] } method
                || !Equal(model.GetSymbolInfo(call).Symbol, method)
            )
            {
                return null;
            }

            return Loop([.. helper.Body.Statements], model, type);
        }

        /// <summary>
        /// The data type and the unlock of <c>var es = instance.Data.Where(d =&gt; d.DataType == "X");</c> and
        /// <c>foreach (var e in es) { await _dataClient.UnlockDataElement(new InstanceIdentifier(instance), Guid.Parse(e.Id)); }</c>.
        /// </summary>
        private static string? Loop(
            IReadOnlyList<StatementSyntax> statements,
            SemanticModel model,
            INamedTypeSymbol type
        )
        {
            if (
                statements
                    is not [
                        LocalDeclarationStatementSyntax
                        {
                            Declaration.Variables: [{ Initializer.Value: var source } variable],
                        },
                        ForEachStatementSyntax { Expression: IdentifierNameSyntax name } loop,
                    ]
                || !Equal(model.GetSymbolInfo(name).Symbol, model.GetDeclaredSymbol(variable))
                || UnlockedDataType(model, source) is not { } dataType
                || (loop.Statement is BlockSyntax { Statements: [var inBlock] } ? inBlock : loop.Statement)
                    is not ExpressionStatementSyntax unlock
                || !IsUnlock(model, unlock, type)
            )
            {
                return null;
            }

            return dataType;
        }

        /// <summary>The X of <c>instance.Data.Where(d =&gt; d.DataType == "X")</c>.</summary>
        private static string? UnlockedDataType(SemanticModel model, ExpressionSyntax source) =>
            model.GetOperation(source)
                is IInvocationOperation
                {
                    TargetMethod: { Name: "Where", ContainingType: var linq },
                    Arguments: [{ Value: var data }, { Value: var predicate }],
                }
            && linq.ToDisplayString() == "System.Linq.Enumerable"
            && WithoutConversions(data)
                is IPropertyReferenceOperation { Property.Name: "Data", Instance: IParameterReferenceOperation }
            && WithoutConversions(predicate)
                is IDelegateCreationOperation
                {
                    Target: IAnonymousFunctionOperation
                    {
                        Symbol.Parameters: [var parameter],
                        Body.Operations: [
                            IReturnOperation
                            {
                                ReturnedValue: IBinaryOperation
                                {
                                    OperatorKind: BinaryOperatorKind.Equals,
                                    LeftOperand: IPropertyReferenceOperation
                                    {
                                        Property.Name: "DataType",
                                        Instance: IParameterReferenceOperation dataElement,
                                    },
                                    RightOperand: ILiteralOperation
                                    {
                                        ConstantValue: { HasValue: true, Value: string id }
                                    },
                                },
                            },
                        ],
                    },
                }
            && Equal(dataElement.Parameter, parameter)
                ? id
                : null;

        /// <summary>
        /// Whether the statement is
        /// <c>await _dataClient.UnlockDataElement(new InstanceIdentifier(instance), Guid.Parse(e.Id));</c> on an
        /// <c>IDataClient</c> field of the class, passing nothing else.
        /// </summary>
        private static bool IsUnlock(SemanticModel model, ExpressionStatementSyntax statement, INamedTypeSymbol type) =>
            model.GetOperation(statement)
                is IExpressionStatementOperation { Operation: IAwaitOperation { Operation: IInvocationOperation call } }
            && call.TargetMethod.OriginalDefinition is { Name: "UnlockDataElement" } method
            && method.ContainingType.ToDisplayString() == DataClientName
            && CSharpSemanticQueries.IsAltinnAppSymbol(method)
            && WithoutConversions(call.Instance)
                is IFieldReferenceOperation { Instance: IInstanceReferenceOperation, Field: var field }
            && Equal(field.ContainingType, type)
            && call.Arguments.All(argument =>
                argument.Parameter?.Name switch
                {
                    "instanceIdentifier" => WithoutConversions(argument.Value)
                        is IObjectCreationOperation
                        {
                            Initializer: null,
                            Constructor.ContainingType: var identifier,
                            Arguments: [{ Value: IParameterReferenceOperation }],
                        }
                        && identifier.ToDisplayString() == InstanceIdentifierName,
                    "dataGuid" => WithoutConversions(argument.Value)
                        is IInvocationOperation
                        {
                            TargetMethod: { Name: "Parse", ContainingType: var guid },
                            Arguments: [
                                {
                                    Value: IPropertyReferenceOperation
                                    {
                                        Property.Name: "Id",
                                        Instance: ILocalReferenceOperation,
                                    },
                                },
                            ],
                        }
                        && guid.ToDisplayString() == "System.Guid",
                    _ => argument.ArgumentKind == ArgumentKind.DefaultValue,
                }
            );

        /// <summary>The value of a string literal.</summary>
        private static string? Text(ExpressionSyntax expression) =>
            expression is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal
                ? literal.Token.ValueText
                : null;

        private static bool Refers(SemanticModel model, ExpressionSyntax expression, ISymbol symbol) =>
            expression is IdentifierNameSyntax && Equal(model.GetSymbolInfo(expression).Symbol, symbol);

        private static IOperation? WithoutConversions(IOperation? operation)
        {
            while (operation is IConversionOperation { OperatorMethod: null } conversion)
            {
                operation = conversion.Operand;
            }

            return operation;
        }

        private static bool Equal(ISymbol? symbol, ISymbol? other) =>
            SymbolEqualityComparer.Default.Equals(symbol, other);
    }

    private static JsonObject? EarlierBinding(ApplicationMetadataText metadata, UnlockHook unlock)
    {
        if (
            metadata.DataType(unlock.DataType) is not var (match, _)
            || ApplicationMetadataText.Named(match, "taskIds").Any()
            || ApplicationMetadataText.Single(match, "taskId") is not { Value: JsonValue taskIdValue }
            || !taskIdValue.TryGetValue(out string? taskId)
            || taskId is not { Length: > 0 }
            || taskId == unlock.Task
            || ApplicationMetadataText.Named(match, "enablePdfCreation").Count() > 1
        )
        {
            return null;
        }

        return match;
    }

    private static bool HasPdfAtEachTask(JsonObject dataType) =>
        ApplicationMetadataText.Single(dataType, "appLogic") is { Value: JsonObject appLogic }
        && ApplicationMetadataText.Single(appLogic, "classRef") is { Value: JsonValue classRef }
        && classRef.TryGetValue(out string? model)
        && !string.IsNullOrWhiteSpace(model)
        && ApplicationMetadataText.Named(dataType, "enablePdfCreation").SingleOrDefault() is var flag
        && flag.Value?.GetValueKind() == JsonValueKind.True;
}
