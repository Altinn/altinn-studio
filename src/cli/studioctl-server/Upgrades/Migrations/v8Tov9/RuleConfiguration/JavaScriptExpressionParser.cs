using Acornima;
using Acornima.Ast;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

/// <summary>
/// Lowers pure conditional functions to one expression, preserving assignments and return paths.
/// </summary>
internal class JavaScriptExpressionParser
{
    /// <summary>
    /// Lowers supported synchronous conditional rules while preserving local assignments and return paths.
    /// Unsupported effects or scopes produce an unsuccessful result instead of a partial expression.
    /// </summary>
    /// <param name="functionCode">A function expression, including its parameters and body.</param>
    /// <returns>The lowered expression and evaluated initializers, or a failure with its reason.</returns>
    public ParseResult ParseFunction(string functionCode)
    {
        try
        {
            var program = new Parser().ParseScript("(" + functionCode.Trim().TrimEnd(';') + "\n)");
            if (program.Body.Count != 1)
                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.FunctionCount);
            IFunction? function = program.Body[0] switch
            {
                FunctionDeclaration declaration => declaration,
                ExpressionStatement { Expression: FunctionExpression expression } => expression,
                ExpressionStatement { Expression: ArrowFunctionExpression arrow } => arrow,
                _ => null,
            };
            if (function == null || function.Async || function.Generator)
                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.FunctionKind);
            if (function.Params.Count > 1 || (function.Params.Count == 1 && function.Params[0] is not Identifier))
                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.ParameterShape);
            var parameter = function.Params.Count == 1 ? ((Identifier)function.Params[0]).Name : "";
            if (parameter == "undefined")
                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.UndefinedParameter);
            var statements = function.Body switch
            {
                BlockStatement block => block.Body.ToList(),
                Expression expression => [new ReturnStatement(expression)],
                _ => throw new ConditionalSyntaxException(ConditionalSyntaxIssue.FunctionBody),
            };
            var declarations = new HashSet<string>(StringComparer.Ordinal);
            var constants = new HashSet<string>(StringComparer.Ordinal);
            CollectDeclarations(statements, declarations, constants, parameter);
            var lexical = new HashSet<string>(
                statements
                    .OfType<VariableDeclaration>()
                    .Where(declaration => declaration.Kind.ToString() != "Var")
                    .SelectMany(declaration => declaration.Declarations)
                    .SelectMany(binding =>
                        binding.Id is Identifier id
                            ? new[] { id.Name }
                            : ((ObjectPattern)binding.Id)
                                .Properties.OfType<Property>()
                                .Select(property => ((Identifier)property.Value).Name)
                    ),
                StringComparer.Ordinal
            );
            var evaluated = new List<Expression>();
            var loweredStatements = 0;
            var expressionResult = Lower(
                statements,
                new Dictionary<string, Expression>(StringComparer.Ordinal),
                new(StringComparer.Ordinal)
            );
            EnsureExpressionSize(expressionResult);
            foreach (var initializer in evaluated)
                EnsureExpressionSize(initializer);
            return new ParseResult
            {
                Success = true,
                ReturnExpression = expressionResult,
                ObjectParameterName = parameter,
                AllStatements = statements,
                EvaluatedExpressions = evaluated,
            };

            Expression Resolve(
                Expression expression,
                Dictionary<string, Expression> values,
                bool validateEvaluation = false
            )
            {
                var resolved =
                    new ValueSubstitution(values, declarations, parameter).Visit(expression) as Expression
                    ?? throw new ConditionalSyntaxException(ConditionalSyntaxIssue.ExpressionSubstitution);
                if (validateEvaluation)
                    evaluated.Add(resolved);
                return resolved;
            }

            Expression Lower(
                List<Statement> remaining,
                Dictionary<string, Expression> values,
                HashSet<string> initialized
            )
            {
                for (var index = 0; index < remaining.Count; index++)
                {
                    if (++loweredStatements > 2000)
                        throw new ConditionalSyntaxException(ConditionalSyntaxIssue.ControlFlowLimit);
                    var statement = remaining[index];
                    switch (statement)
                    {
                        case EmptyStatement:
                            break;
                        case ReturnStatement result:
                            return result.Argument == null
                                ? new Identifier("undefined")
                                : Resolve(result.Argument, values);
                        case VariableDeclaration declaration:
                            foreach (var binding in declaration.Declarations)
                            {
                                if (binding.Id is Identifier identifier)
                                {
                                    if (binding.Init != null)
                                        values[identifier.Name] = Resolve(binding.Init, values, true);
                                    initialized.Add(identifier.Name);
                                }
                                else if (
                                    binding.Id is ObjectPattern pattern
                                    && binding.Init is Identifier source
                                    && source.Name == parameter
                                )
                                {
                                    foreach (var property in pattern.Properties)
                                    {
                                        if (
                                            property
                                            is not Property
                                            {
                                                Computed: false,
                                                Key: Identifier key,
                                                Value: Identifier local
                                            }
                                        )
                                            throw new ConditionalSyntaxException(ConditionalSyntaxIssue.Destructuring);
                                        values[local.Name] = Resolve(
                                            new MemberExpression(source, key, false, false),
                                            values
                                        );
                                        initialized.Add(local.Name);
                                    }
                                }
                                else
                                    throw new ConditionalSyntaxException(ConditionalSyntaxIssue.Declaration);
                            }
                            break;
                        case ExpressionStatement { Expression: AssignmentExpression assignment }:
                            if (assignment.Operator != Operator.Assignment)
                                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.CompoundAssignment);
                            var assignmentKey = AssignmentKey(assignment.Left, parameter);
                            if (
                                assignmentKey == null
                                || assignment.Left is Identifier && constants.Contains(assignmentKey)
                                || (assignment.Left is Identifier && !declarations.Contains(assignmentKey))
                                || (
                                    assignment.Left is Identifier
                                    && lexical.Contains(assignmentKey)
                                    && !initialized.Contains(assignmentKey)
                                )
                            )
                                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.InvalidAssignmentTarget);
                            values[assignmentKey] = Resolve(assignment.Right, values, true);
                            break;
                        case IfStatement branch:
                            var test = Resolve(branch.Test, values);
                            var tail = remaining.Skip(index + 1).ToList();
                            var whenTrue = Lower(
                                BranchStatements(branch.Consequent).Concat(tail).ToList(),
                                new(values, StringComparer.Ordinal),
                                new(initialized, StringComparer.Ordinal)
                            );
                            var whenFalse = Lower(
                                BranchStatements(branch.Alternate).Concat(tail).ToList(),
                                new(values, StringComparer.Ordinal),
                                new(initialized, StringComparer.Ordinal)
                            );
                            return new ConditionalExpression(test, whenTrue, whenFalse);
                        case BlockStatement block:
                            return Lower(block.Body.Concat(remaining.Skip(index + 1)).ToList(), values, initialized);
                        default:
                            throw new ConditionalSyntaxException(
                                ConditionalSyntaxIssue.Statement,
                                statement.Type.ToString()
                            );
                    }
                }
                // The caller converts the result to a boolean, so implicit undefined remains falsy.
                return new Identifier("undefined");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new ParseResult
            {
                Success = false,
                Failure = exception is ConditionalSyntaxException rejection
                    ? rejection.Failure
                    : new ConditionalFailure.ParserError(exception.Message),
            };
        }
    }

    private sealed class ConditionalSyntaxException(ConditionalSyntaxIssue issue, string? symbol = null)
        : NotSupportedException
    {
        internal ConditionalFailure.Syntax Failure { get; } = new(issue, symbol);
    }

    private static IEnumerable<Statement> BranchStatements(Statement? statement) =>
        statement switch
        {
            null => [],
            BlockStatement block => block.Body,
            _ => [statement],
        };

    private static void EnsureExpressionSize(Expression expression)
    {
        var pending = new Stack<(Node Node, int Depth)>();
        pending.Push((expression, 0));
        var count = 0;
        while (pending.TryPop(out var current))
        {
            // Substituted locals can share an expression DAG. Count its expanded size,
            // since a short series of x = x || x doubles the eventual JSON each time.
            if (++count > 8000 || current.Depth > 48)
                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.ExpansionLimit);
            foreach (var child in current.Node.ChildNodes)
                pending.Push((child, current.Depth + 1));
        }
    }

    private static void CollectDeclarations(
        IEnumerable<Statement> statements,
        HashSet<string> names,
        HashSet<string> constants,
        string parameter,
        bool nested = false
    )
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case VariableDeclaration declaration:
                    if (nested && declaration.Kind.ToString() is "Let" or "Const")
                        throw new ConditionalSyntaxException(ConditionalSyntaxIssue.BlockScopedVariables);
                    foreach (var binding in declaration.Declarations)
                    {
                        var locals = binding.Id switch
                        {
                            Identifier identifier => new[] { identifier.Name },
                            ObjectPattern pattern => pattern
                                .Properties.OfType<Property>()
                                .Select(property => (property.Value as Identifier)?.Name),
                            _ => throw new ConditionalSyntaxException(ConditionalSyntaxIssue.VariableBinding),
                        };
                        foreach (var local in locals)
                        {
                            if (local == null || local == parameter || !names.Add(local))
                                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.RepeatedDeclaration);
                            if (declaration.Kind.ToString() == "Const")
                                constants.Add(local);
                        }
                    }
                    break;
                case IfStatement branch:
                    CollectDeclarations(BranchStatements(branch.Consequent), names, constants, parameter, nested: true);
                    CollectDeclarations(BranchStatements(branch.Alternate), names, constants, parameter, nested: true);
                    break;
                case BlockStatement block:
                    CollectDeclarations(block.Body, names, constants, parameter, nested: true);
                    break;
            }
        }
    }

    private static string? AssignmentKey(Node node, string parameter) =>
        node switch
        {
            Identifier identifier when identifier.Name != parameter => identifier.Name,
            MemberExpression { Object: Identifier source, Computed: false, Property: Identifier property }
                when source.Name == parameter => parameter + "." + property.Name,
            MemberExpression { Object: Identifier source, Computed: true, Property: StringLiteral property }
                when source.Name == parameter => parameter + "." + property.Value,
            _ => null,
        };

    private sealed class ValueSubstitution(
        Dictionary<string, Expression> values,
        HashSet<string> declarations,
        string parameter
    ) : AstRewriter
    {
        protected override object VisitIdentifier(Identifier node)
        {
            if (values.TryGetValue(node.Name, out var value))
                return value;
            if (declarations.Contains(node.Name))
                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.ReadBeforeAssignment, node.Name);
            return node;
        }

        protected override object VisitMemberExpression(MemberExpression node)
        {
            var key = AssignmentKey(node, parameter);
            if (key != null && values.TryGetValue(key, out var value))
                return value;
            var resolved = new MemberExpression(
                Visit(node.Object) as Expression
                    ?? throw new ConditionalSyntaxException(ConditionalSyntaxIssue.MemberSubstitution),
                node.Computed
                    ? Visit(node.Property) as Expression
                        ?? throw new ConditionalSyntaxException(ConditionalSyntaxIssue.ComputedPropertySubstitution)
                    : node.Property,
                node.Computed,
                node.Optional
            );
            // An alias of the input object keeps its reference when a property changes.
            // Scalar aliases were already replaced above, so they keep their earlier value.
            key = AssignmentKey(resolved, parameter);
            return key != null && values.TryGetValue(key, out value) ? value : resolved;
        }

        protected override object VisitCallExpression(CallExpression node)
        {
            if (
                node.Callee is not MemberExpression { Computed: false, Property: Identifier method }
                || (
                    method.Name is not ("includes" or "indexOf" or "endsWith")
                    && node.Callee
                        is not MemberExpression { Object: Identifier { Name: "conditionalRuleHandlerObject" } }
                )
            )
                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.ImpureCall);
            if (
                node.Callee is MemberExpression { Object: Identifier { Name: "conditionalRuleHandlerObject" } }
                && values.Keys.Any(key => key.StartsWith(parameter + ".", StringComparison.Ordinal))
            )
                throw new ConditionalSyntaxException(ConditionalSyntaxIssue.HelperAfterMutation);
            return base.VisitCallExpression(node)
                ?? throw new ConditionalSyntaxException(ConditionalSyntaxIssue.CallSubstitution);
        }

        protected override object VisitAssignmentExpression(AssignmentExpression node) =>
            throw new ConditionalSyntaxException(ConditionalSyntaxIssue.AssignmentExpression);

        protected override object VisitUnaryExpression(UnaryExpression node) =>
            node is UpdateExpression || node.Operator == Operator.Delete
                ? throw new ConditionalSyntaxException(ConditionalSyntaxIssue.UpdateExpression)
                : base.VisitUnaryExpression(node)
                    ?? throw new ConditionalSyntaxException(ConditionalSyntaxIssue.UnarySubstitution);

        protected override object VisitNewExpression(NewExpression node) =>
            throw new ConditionalSyntaxException(ConditionalSyntaxIssue.ObjectConstruction);

        protected override object VisitSequenceExpression(SequenceExpression node) =>
            throw new ConditionalSyntaxException(ConditionalSyntaxIssue.Sequence);

        protected override object VisitFunctionExpression(FunctionExpression node) =>
            throw new ConditionalSyntaxException(ConditionalSyntaxIssue.LocalFunction);

        protected override object VisitArrowFunctionExpression(ArrowFunctionExpression node) =>
            throw new ConditionalSyntaxException(ConditionalSyntaxIssue.LocalFunction);
    }
}

internal class ParseResult
{
    public bool Success { get; set; }
    public Expression? ReturnExpression { get; set; }
    public string ObjectParameterName { get; set; } = "obj";
    public ConditionalFailure? Failure { get; init; }
    public List<Statement>? AllStatements { get; set; }
    public List<Expression> EvaluatedExpressions { get; set; } = [];
}
