using Acornima;
using Acornima.Ast;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

/// <summary>A function of the conditional rules of <c>RuleHandler.js</c>, as it is written there.</summary>
internal sealed record ConditionalFunction(string Name, string Implementation);

/// <summary>A function of the data processing rules (<c>ruleHandlerObject</c>) of <c>RuleHandler.js</c>.</summary>
internal sealed record DataProcessingFunction(string Name, string Implementation, string ParameterName, IFunction Ast);

/// <summary>
/// What the rules of a layout set can call in its <c>RuleHandler.js</c>: the functions of
/// <c>conditionalRuleHandlerObject</c> and <c>ruleHandlerObject</c>, and the constants of the script. The app frontend
/// of a v8 app runs the script, and calls a function by the name a rule gives.
/// </summary>
internal sealed class RuleHandler
{
    private const string ConditionalObject = "conditionalRuleHandlerObject";
    private const string DataProcessingObject = "ruleHandlerObject";

    private RuleHandler(
        IReadOnlyDictionary<string, ConditionalFunction> functions,
        IReadOnlyDictionary<string, DataProcessingFunction> dataProcessing,
        IReadOnlyDictionary<string, object?> constants
    )
    {
        Functions = functions;
        DataProcessing = dataProcessing;
        Constants = constants;
    }

    /// <summary>The conditional functions by name.</summary>
    public IReadOnlyDictionary<string, ConditionalFunction> Functions { get; }

    /// <summary>The data processing functions by name.</summary>
    public IReadOnlyDictionary<string, DataProcessingFunction> DataProcessing { get; }

    /// <summary>
    /// The variables of the script that are given a number, a text, true or false, or null, and never another value.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Constants { get; }

    /// <summary>Reads the script, or says why it is not JavaScript.</summary>
    public static RuleHandler? Read(string script, out string? error)
    {
        Script program;
        try
        {
            program = new Parser().ParseScript(script);
        }
        catch (ParseErrorException exception)
        {
            error = exception.Message;
            return null;
        }

        error = null;
        var assigned = AssignedNames(program).ToHashSet(StringComparer.Ordinal);
        var functions = new Dictionary<string, ConditionalFunction>(StringComparer.Ordinal);
        var dataProcessing = new Dictionary<string, DataProcessingFunction>(StringComparer.Ordinal);
        var constants = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var declarator in program.Body.OfType<VariableDeclaration>().SelectMany(each => each.Declarations))
        {
            if (declarator.Id is not Identifier identifier || assigned.Contains(identifier.Name))
                continue;
            if (declarator.Init is Literal { Value: null or int or long or double or float or string or bool } literal)
                constants[identifier.Name] = literal.Value;
        }

        foreach (var (name, source, _) in ObjectFunctions(program, script, ConditionalObject, assigned))
            functions[name] = new ConditionalFunction(name, source);

        foreach (var (name, source, ast) in ObjectFunctions(program, script, DataProcessingObject, assigned))
        {
            var parameter = ast.Params.Count > 0 && ast.Params[0] is Identifier id ? id.Name : string.Empty;
            dataProcessing[name] = new DataProcessingFunction(name, source, parameter, ast);
        }

        return new RuleHandler(functions, dataProcessing, constants);
    }

    // The functions declared on a top-level handler object, skipping any that the script reassigns.
    private static IEnumerable<(string Name, string Source, IFunction Ast)> ObjectFunctions(
        Script program,
        string script,
        string objectName,
        HashSet<string> assigned
    )
    {
        var declared = program
            .Body.OfType<VariableDeclaration>()
            .SelectMany(each => each.Declarations)
            .FirstOrDefault(each => each.Id is Identifier id && id.Name == objectName);
        if (declared?.Init is not ObjectExpression handler || assigned.Contains(objectName))
            yield break;

        foreach (var property in handler.Properties.OfType<Property>())
        {
            var name = property.Key switch
            {
                Identifier key => key.Name,
                Literal { Value: string key } => key,
                _ => null,
            };
            if (name is null || assigned.Contains(objectName + "." + name))
                continue;
            IFunction? ast = property.Value switch
            {
                FunctionExpression function => function,
                ArrowFunctionExpression arrow => arrow,
                _ => null,
            };
            if (ast is null)
                continue;
            var body = script[ast.Range.Start..ast.Range.End];
            var source = ast is FunctionExpression ? "(" + body + ")" : body;
            yield return (name, source, ast);
        }
    }

    // The names the script assigns to outside the functions that shadow them: a variable, or a property of one as
    // the variable's name, a dot and the property's.
    private static IEnumerable<string> AssignedNames(Node node, HashSet<string>? shadowed = null)
    {
        shadowed ??= new(StringComparer.Ordinal);
        if (node is IFunction function)
        {
            shadowed = new(shadowed, StringComparer.Ordinal);
            shadowed.UnionWith(function.Params.SelectMany(BoundNames));
            shadowed.UnionWith(HoistedNames(function.Body));
        }
        if (node is BlockStatement block)
        {
            shadowed = new(shadowed, StringComparer.Ordinal);
            shadowed.UnionWith(
                block
                    .Body.OfType<VariableDeclaration>()
                    .Where(declaration => declaration.Kind != VariableDeclarationKind.Var)
                    .SelectMany(declaration => declaration.Declarations.SelectMany(binding => BoundNames(binding.Id)))
            );
        }
        if (node is CatchClause { Param: { } caught })
        {
            shadowed = new(shadowed, StringComparer.Ordinal);
            shadowed.UnionWith(BoundNames(caught));
        }
        if (node is AssignmentExpression assignment)
        {
            foreach (var name in BoundNames(assignment.Left).Where(name => !shadowed.Contains(name)))
                yield return name;
            foreach (var member in AssignedMembers(assignment.Left))
            {
                if (member.Object is Identifier owner && !shadowed.Contains(owner.Name))
                    yield return member switch
                    {
                        { Computed: false, Property: Identifier property } => owner.Name + "." + property.Name,
                        { Computed: true, Property: StringLiteral property } => owner.Name + "." + property.Value,
                        _ => owner.Name,
                    };
            }
        }
        if (node is UpdateExpression { Argument: Identifier updated } && !shadowed.Contains(updated.Name))
            yield return updated.Name;
        foreach (var name in node.ChildNodes.SelectMany(child => AssignedNames(child, shadowed)))
            yield return name;
    }

    private static IEnumerable<MemberExpression> AssignedMembers(Node node) =>
        node switch
        {
            MemberExpression member => [member],
            Property property => AssignedMembers(property.Value),
            AssignmentPattern pattern => AssignedMembers(pattern.Left),
            _ => node.ChildNodes.SelectMany(AssignedMembers),
        };

    private static IEnumerable<string> HoistedNames(Node node)
    {
        if (node is IFunction)
            return [];
        var own = node is VariableDeclaration { Kind: VariableDeclarationKind.Var } declaration
            ? declaration.Declarations.SelectMany(binding => BoundNames(binding.Id))
            : [];
        return own.Concat(node.ChildNodes.SelectMany(HoistedNames));
    }

    private static IEnumerable<string> BoundNames(Node node) =>
        node switch
        {
            Identifier identifier => [identifier.Name],
            Property property => BoundNames(property.Value),
            AssignmentPattern pattern => BoundNames(pattern.Left),
            MemberExpression => [],
            _ => node.ChildNodes.SelectMany(BoundNames),
        };
}
