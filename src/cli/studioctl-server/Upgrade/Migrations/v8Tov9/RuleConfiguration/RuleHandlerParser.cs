using Acornima;
using Acornima.Ast;
using Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.Models;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

/// <summary>
/// Parses RuleHandler.js files to extract function implementations using Acornima AST parser
/// </summary>
internal sealed class RuleHandlerParser
{
    // Through these a script can reach the global object or code this parser never sees, so it can add a handler
    // object or a member by a name that appears nowhere as a plain member. Only a reference reaches them, not a
    // member name or an object key of the same name.
    private static readonly HashSet<string> _globalNames = new(StringComparer.Ordinal)
    {
        "window",
        "globalThis",
        "self",
        "top",
        "parent",
        "frames",
        "document",
        "eval",
        "Function",
        "Reflect",
        "setTimeout",
        "setInterval",
    };

    // These reach a prototype in any position, including as a member name or an object key.
    private static readonly HashSet<string> _prototypeNames = new(StringComparer.Ordinal)
    {
        "constructor",
        "prototype",
        "__proto__",
        "__defineGetter__",
        "__defineSetter__",
        "getPrototypeOf",
    };

    private readonly string _ruleHandlerPath;
    private readonly Dictionary<string, JavaScriptFunction> _conditionalFunctions = new();
    private readonly Dictionary<string, JavaScriptFunction> _dataProcessingFunctions = new();
    private readonly Dictionary<string, object?> _globalConstants = new();
    private HashSet<string>? _conditionalNames;
    private bool _lacksConditionalObject;
    private HashSet<string>? _dataProcessingNames;

    private readonly Action<string>? _warn;

    public RuleHandlerParser(string ruleHandlerPath, Action<string>? warn = null)
    {
        _warn = warn;
        _ruleHandlerPath = ruleHandlerPath;
    }

    /// <summary>
    /// Parse the RuleHandler.js file
    /// </summary>
    public void Parse() => Parse(File.Exists(_ruleHandlerPath) ? File.ReadAllText(_ruleHandlerPath) : null);

    internal void Parse(string? jsContent)
    {
        _conditionalFunctions.Clear();
        _dataProcessingFunctions.Clear();
        _globalConstants.Clear();
        _conditionalNames = null;
        _lacksConditionalObject = false;
        _dataProcessingNames = null;
        if (jsContent is null)
            return;
        try
        {
            var parser = new Parser();
            var program = parser.ParseScript(jsContent);

            // Extract global constants first (they may be used in function bodies)
            ExtractGlobalConstants(program);

            ExtractFunctionsFromObject(program, jsContent, "conditionalRuleHandlerObject", _conditionalFunctions);
            ExtractFunctionsFromObject(program, jsContent, "ruleHandlerObject", _dataProcessingFunctions);
            var assigned = AssignedNames(program).ToHashSet(StringComparer.Ordinal);
            RemoveReassigned("conditionalRuleHandlerObject", _conditionalFunctions);
            RemoveReassigned("ruleHandlerObject", _dataProcessingFunctions);
            if (!ReachesBeyondTheScript(program))
            {
                _lacksConditionalObject = !jsContent.Contains("conditionalRuleHandlerObject", StringComparison.Ordinal);
                _conditionalNames = DeclaredNames(program, "conditionalRuleHandlerObject", assigned);
                _dataProcessingNames = DeclaredNames(program, "ruleHandlerObject", assigned);
            }

            void RemoveReassigned(string owner, Dictionary<string, JavaScriptFunction> functions)
            {
                foreach (var key in functions.Keys.ToArray())
                    if (assigned.Contains(owner) || assigned.Contains(owner + "." + key))
                        functions.Remove(key);
            }
        }
        catch (Exception ex)
        {
            _warn?.Invoke(UpgradeFinding.FormatException(ex));
        }
    }

    /// <summary>
    /// Get conditional rendering function by name
    /// </summary>
    public JavaScriptFunction? GetConditionalFunction(string functionName)
    {
        return _conditionalFunctions.GetValueOrDefault(functionName);
    }

    /// <summary>
    /// Get data processing function by name
    /// </summary>
    public JavaScriptFunction? GetDataProcessingFunction(string functionName)
    {
        return _dataProcessingFunctions.GetValueOrDefault(functionName);
    }

    /// <summary>
    /// Whether the handler object certainly has no member of this name, so the v8 frontend skipped rules that
    /// select it. False when the script could not be parsed or could add the member in a way this parser does
    /// not follow.
    /// </summary>
    public bool LacksDataProcessingFunction(string functionName) =>
        _dataProcessingNames?.Contains(functionName) == false;

    /// <summary>
    /// <see cref="LacksDataProcessingFunction"/> for the conditional rendering handler object.
    /// </summary>
    public bool LacksConditionalFunction(string functionName) => _conditionalNames?.Contains(functionName) == false;

    /// <summary>
    /// Whether the script certainly never creates conditionalRuleHandlerObject, so the v8 frontend skipped every
    /// conditional rendering rule, as it did without a handler file.
    /// </summary>
    public bool LacksConditionalObject => _lacksConditionalObject;

    /// <summary>
    /// Get all global constants extracted from the file
    /// </summary>
    public IReadOnlyDictionary<string, object?> GetGlobalConstants()
    {
        return _globalConstants;
    }

    /// <summary>
    /// Get all conditional functions for cross-function inlining
    /// </summary>
    public Dictionary<string, JavaScriptFunction> GetAllConditionalFunctions()
    {
        return _conditionalFunctions;
    }

    /// <summary>
    /// Extract functions from a JavaScript object declaration using AST
    /// </summary>
    private static void ExtractFunctionsFromObject(
        Script program,
        string source,
        string objectName,
        Dictionary<string, JavaScriptFunction> targetDict
    )
    {
        // Find the variable declaration for the object
        foreach (var statement in program.Body)
        {
            if (statement is VariableDeclaration varDecl)
            {
                foreach (var declarator in varDecl.Declarations)
                {
                    if (declarator.Id is Identifier identifier && identifier.Name == objectName)
                    {
                        // Found the object, now extract its functions
                        if (declarator.Init is ObjectExpression objExpr)
                        {
                            ExtractFunctionsFromObjectExpression(objExpr, source, targetDict);
                        }
                        return;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Extract functions from an ObjectExpression AST node
    /// </summary>
    private static void ExtractFunctionsFromObjectExpression(
        ObjectExpression objExpr,
        string source,
        Dictionary<string, JavaScriptFunction> targetDict
    )
    {
        foreach (var property in objExpr.Properties)
        {
            if (property is Property prop)
            {
                // Get the function name from the property key
                string? functionName = null;
                if (prop.Key is Identifier keyId)
                {
                    functionName = keyId.Name;
                }
                else if (prop.Key is Literal keyLit && keyLit.Value is string keyStr)
                {
                    functionName = keyStr;
                }

                if (functionName == null)
                {
                    continue;
                }

                // Check if the value is a function (regular function or arrow function)
                IFunction? function = prop.Value switch
                {
                    FunctionExpression fe => fe,
                    ArrowFunctionExpression arrowFn => arrowFn,
                    _ => null,
                };

                if (function != null)
                {
                    var paramName =
                        function.Params.Count > 0 && function.Params[0] is Identifier paramId
                            ? paramId.Name
                            : string.Empty;

                    targetDict[functionName] = new JavaScriptFunction
                    {
                        Name = functionName,
                        Implementation = FunctionSource(function, source),
                        ParameterName = paramName,
                        FunctionAst = function,
                    };
                }
            }
        }
    }

    // The member names of a handler object declared once as an object literal. Null for a spread, a computed key,
    // a reassignment or any use of the object other than one named member, all of which can add members.
    private static HashSet<string>? DeclaredNames(Script program, string owner, HashSet<string> assigned)
    {
        // A second declaration is another use of the name, which the member check below rejects.
        var declaration = program
            .Body.OfType<VariableDeclaration>()
            .SelectMany(statement => statement.Declarations)
            .FirstOrDefault(declarator => declarator.Id is Identifier identifier && identifier.Name == owner);
        if (declaration?.Init is not ObjectExpression literal)
            return null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in literal.Properties)
        {
            if (node is not Property { Computed: false } property)
                return null;
            switch (property.Key)
            {
                case Identifier key:
                    names.Add(key.Name);
                    break;
                case StringLiteral key when key.Value != "__proto__":
                    names.Add(key.Value);
                    break;
                default:
                    return null;
            }
        }
        if (!UsesNamedMembersOnly(program, owner, declaration))
            return null;
        var prefix = owner + ".";
        names.UnionWith(
            assigned
                .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
                .Select(name => name[prefix.Length..])
        );
        return names;
    }

    private static bool UsesNamedMembersOnly(Node node, string owner, VariableDeclarator declaration)
    {
        if (ReferenceEquals(node, declaration))
            return declaration.Init is null || UsesNamedMembersOnly(declaration.Init, owner, declaration);
        if (node is MemberExpression { Computed: false, Object: Identifier member } && member.Name == owner)
            return true;
        if (node is Identifier identifier)
            return identifier.Name != owner;
        return node.ChildNodes.All(child => UsesNamedMembersOnly(child, owner, declaration));
    }

    private static bool ReachesBeyondTheScript(Node node) =>
        node switch
        {
            ThisExpression or WithStatement or ImportExpression => true,
            Identifier identifier => _globalNames.Contains(identifier.Name) || IsPrototypeName(identifier),
            MemberExpression { Computed: false } member => IsPrototypeName(member.Property)
                || ReachesBeyondTheScript(member.Object),
            // The value of a shorthand property such as { parent } is still a reference.
            Property { Computed: false } property => IsPrototypeName(property.Key)
                || ReachesBeyondTheScript(property.Value),
            _ => node.ChildNodes.Any(ReachesBeyondTheScript),
        };

    private static bool IsPrototypeName(Node name) =>
        name is Identifier identifier && _prototypeNames.Contains(identifier.Name);

    // Acornima's offsets belong to the exact revision we parsed. The file may have changed
    // on disk since the legacy inputs were captured.
    private static string FunctionSource(IFunction function, string source)
    {
        var body = source[function.Range.Start..function.Range.End];
        return function is FunctionExpression ? $"({body})" : body;
    }

    /// <summary>
    /// Extract global constants from variable declarations at the top level of the script
    /// Only extracts simple literal values (numbers, strings, booleans, null)
    /// </summary>
    private void ExtractGlobalConstants(Script program)
    {
        var assignedNames = AssignedNames(program).ToHashSet(StringComparer.Ordinal);
        foreach (var statement in program.Body)
        {
            if (statement is VariableDeclaration varDecl)
            {
                foreach (var declarator in varDecl.Declarations)
                {
                    // Only extract simple constant assignments: var NAME = value;
                    if (
                        declarator.Id is Identifier identifier
                        && declarator.Init is Literal literal
                        && !assignedNames.Contains(identifier.Name)
                    )
                    {
                        var constantName = identifier.Name;
                        var constantValue = literal.Value;

                        // Only store simple literal values (numbers, strings, booleans, null)
                        if (constantValue is int or long or double or float or string or bool || constantValue == null)
                        {
                            _globalConstants[constantName] = constantValue;
                        }
                    }
                }
            }
        }
    }

    private static IEnumerable<string> AssignedNames(Node node, HashSet<string>? shadowed = null)
    {
        shadowed ??= new(StringComparer.Ordinal);
        if (node is IFunction function)
        {
            shadowed = new(shadowed, StringComparer.Ordinal);
            shadowed.UnionWith(function.Params.SelectMany(AssignmentNames));
            shadowed.UnionWith(HoistedNames(function.Body));
        }
        if (node is BlockStatement block)
        {
            shadowed = new(shadowed, StringComparer.Ordinal);
            shadowed.UnionWith(
                block
                    .Body.OfType<VariableDeclaration>()
                    .Where(declaration => declaration.Kind.ToString() != "Var")
                    .SelectMany(declaration =>
                        declaration.Declarations.SelectMany(binding => AssignmentNames(binding.Id))
                    )
            );
        }
        if (node is CatchClause { Param: { } binding })
        {
            shadowed = new(shadowed, StringComparer.Ordinal);
            shadowed.UnionWith(AssignmentNames(binding));
        }
        if (node is AssignmentExpression assignment)
        {
            foreach (var name in AssignmentNames(assignment.Left))
                if (!shadowed.Contains(name))
                    yield return name;
            foreach (var member in AssignedMembers(assignment.Left))
                if (member.Object is Identifier owner && !shadowed.Contains(owner.Name))
                    yield return member switch
                    {
                        { Computed: false, Property: Identifier property } => owner.Name + "." + property.Name,
                        { Computed: true, Property: StringLiteral property } => owner.Name + "." + property.Value,
                        _ => owner.Name,
                    };
        }
        if (node is UpdateExpression { Argument: Identifier identifier } && !shadowed.Contains(identifier.Name))
            yield return identifier.Name;
        foreach (var child in node.ChildNodes)
        {
            foreach (var name in AssignedNames(child, shadowed))
                yield return name;
        }
    }

    private static IEnumerable<MemberExpression> AssignedMembers(Node node)
    {
        if (node is MemberExpression member)
            yield return member;
        else if (node is Property property)
        {
            foreach (var target in AssignedMembers(property.Value))
                yield return target;
        }
        else if (node is AssignmentPattern assignment)
        {
            foreach (var target in AssignedMembers(assignment.Left))
                yield return target;
        }
        else
        {
            foreach (var child in node.ChildNodes)
            {
                foreach (var target in AssignedMembers(child))
                    yield return target;
            }
        }
    }

    private static IEnumerable<string> HoistedNames(Node node)
    {
        if (node is IFunction)
            yield break;
        if (node is VariableDeclaration declaration && declaration.Kind.ToString() == "Var")
            foreach (var name in declaration.Declarations.SelectMany(binding => AssignmentNames(binding.Id)))
                yield return name;
        foreach (var child in node.ChildNodes)
        {
            foreach (var name in HoistedNames(child))
                yield return name;
        }
    }

    private static IEnumerable<string> AssignmentNames(Node node)
    {
        if (node is Identifier identifier)
            yield return identifier.Name;
        else if (node is Property property)
        {
            foreach (var name in AssignmentNames(property.Value))
                yield return name;
        }
        else if (node is AssignmentPattern assignment)
        {
            foreach (var name in AssignmentNames(assignment.Left))
                yield return name;
        }
        else if (node is not MemberExpression)
        {
            foreach (var child in node.ChildNodes)
            {
                foreach (var name in AssignmentNames(child))
                    yield return name;
            }
        }
    }
}
