using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Altinn.Studio.Cli.Upgrade.V8ToV9.RemovableHook;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal static partial class Diagnostics
{
    private const string Http = "Microsoft.AspNetCore.Http.HttpContext";

    public static void Callback(MethodPlan plan, Transition graph, Identity? identity, bool available)
    {
        string entry = plan.Entry.Body.Name;
        void Read(SyntaxNode site, string what, bool request = false)
        {
            var message = request
                ? "v9 runs the hook in the workflow engine's callback request, which has none of the caller's cookies, headers, query values or token. Store what the hook needs in the data model before the transition, for example in a data processor, and read it from there."
                : "In a v9 workflow callback, IAuthenticationContext.Current is an Authenticated.App. With Altinn.App 9.0.0-preview.17 or later, use Authenticated.App.OnBehalfOf to identify the user, system user or service owner who started the transition. Check that missing caller details cannot overwrite saved values.";
            plan.Manual(site, $"reads {what} in {entry}. {message}");
        }
        foreach (var op in plan.Body.Operations)
        {
            var node = op.Syntax;
            if (op is IInvocationOperation invocation)
            {
                var method = invocation.TargetMethod;
                if (
                    method.Name is "GetService" or "GetRequiredService"
                    && method.TypeArguments is [var argument]
                    && Storage.ClientOf(argument) != null
                )
                    plan.Warn(
                        node,
                        $"{argument.Name} is reachable from {entry} through a service provider but was not followed (a service locator). If it runs during the transition it fails in v9; use the mutator there."
                    );
                if (
                    method.Name is "Add" or "Remove" or "RemoveAll" or "Insert" or "Clear"
                    && invocation.Instance is IPropertyReferenceOperation { Property.Name: "Data" } data
                    && identity?.Of(data.Instance) == Part.Instance
                    && !plan.Removed(node)
                    && plan.Calls.Count > 0
                )
                    plan.Warn(
                        node,
                        "this changes instance.Data by hand; the mutator's Instance is the engine's view, and the change is not saved."
                    );
                if (
                    method.Name
                    is "GetAsync"
                        or "PostAsync"
                        or "PutAsync"
                        or "PatchAsync"
                        or "DeleteAsync"
                        or "SendAsync"
                )
                {
                    for (
                        ITypeSymbol? type = method.IsExtensionMethod
                            ? method.Parameters[0].Type
                            : method.ContainingType;
                        type != null;
                        type = type.BaseType
                    )
                    {
                        if (type.ToDisplayString() != "System.Net.Http.HttpClient")
                            continue;
                        if (
                            node.FirstAncestorOrSelf<TypeDeclarationSyntax>()
                                ?.DescendantNodes()
                                .OfType<IdentifierNameSyntax>()
                                .Any(n => n.Identifier.ValueText == "ApiStorageEndpoint") == true
                        )
                            plan.Manual(
                                node,
                                $"HttpClient.{method.Name} calls Storage over HTTP; use the mutator, with OverrideAuthenticationMethod for a data type that needs the service owner's token."
                            );
                        else if (
                            plan
                                .Body.Declaration.DescendantTokens()
                                .Any(t => t.ValueText.Contains("/instances", StringComparison.Ordinal))
                        )
                            plan.Manual(
                                node,
                                $"HttpClient.{method.Name} writes to another instance (through an app's instances API) from a process hook. The mutator covers only this instance, and the step may run more than once: make the call idempotent or move it out of the transition."
                            );
                        break;
                    }
                }
            }
            if (!plan.Entry.Callback)
                continue;
            if (
                op is IPropertyReferenceOperation { Property.Name: "Current" } auth
                && auth.Property.ContainingType.ToDisplayString()
                    == "Altinn.App.Core.Features.Auth.IAuthenticationContext"
            )
            {
                if (
                    node.Parent is SwitchExpressionSyntax selection
                    && selection.Arms.Any(a =>
                        a.Pattern
                            is DeclarationPatternSyntax
                            {
                                Type: QualifiedNameSyntax { Right.Identifier.ValueText: "App" },
                                Designation: SingleVariableDesignationSyntax app
                            }
                        && a.Expression.DescendantNodesAndSelf()
                            .OfType<MemberAccessExpressionSyntax>()
                            .Any(m =>
                                m.Name.Identifier.ValueText == "OnBehalfOf"
                                && m.Expression.ToString() == app.Identifier.Text
                            )
                    )
                )
                    continue;
                if (auth.Parent is IInvocationOperation { TargetMethod.Name: "GetLanguage", Arguments.Length: 0 })
                    plan.Manual(
                        node,
                        $"IAuthenticationContext.Current.GetLanguage() in {entry} returns nb in a workflow callback. Use IInstanceDataMutator.Language for the language of the transition."
                    );
                else
                    Read(node, "IAuthenticationContext.Current");
            }
            if (
                op is IFieldReferenceOperation field
                && field.Type?.ToDisplayString() == "System.Security.Claims.ClaimsPrincipal"
                && field.Field.ContainingType.InstanceConstructors.Any(c =>
                    graph.Bodies.TryGetValue(c, out var ctor)
                    && ctor.Operations.OfType<ISimpleAssignmentOperation>()
                        .Any(a =>
                            Same(Identity.Symbol(a.Target), field.Field)
                            && a.Value.DescendantsAndSelf()
                                .OfType<IPropertyReferenceOperation>()
                                .Any(p =>
                                    p.Property.Name == "User" && p.Property.ContainingType.ToDisplayString() == Http
                                )
                        )
                )
            )
                Read(node, field.Field.Name + " (cached from HttpContext.User)");
            if (
                op is not IMemberReferenceOperation member
                || op.Type?.OriginalDefinition.ToDisplayString() != Http
                || node is not ExpressionSyntax chain
            )
                continue;
            var name = member.Member.Name;
            while (
                chain.Parent is ExpressionSyntax outer
                && outer switch
                {
                    MemberAccessExpressionSyntax access => access.Expression == chain,
                    ConditionalAccessExpressionSyntax conditional => conditional.Expression == chain
                        || conditional.WhenNotNull == chain,
                    InvocationExpressionSyntax call => call.Expression == chain,
                    ElementAccessExpressionSyntax index => index.Expression == chain,
                    PostfixUnaryExpressionSyntax postfix => postfix.IsKind(
                        SyntaxKind.SuppressNullableWarningExpression
                    ),
                    _ => false,
                }
            )
                chain = outer;
            var tail = chain
                .ToString()[Math.Min(node.Span.End - chain.SpanStart, chain.Span.Length)..]
                .TrimStart('?', '!', '.');
            var next = tail.Split('.', '?', '[')[0];
            if (
                next is "RequestAborted" or "RequestServices" or "TraceIdentifier"
                || next.Length == 0 && name != "HttpContext"
            )
                continue;
            if (
                available
                && tail.Replace("?", "", StringComparison.Ordinal) switch
                {
                    "Request.Query[\"language\"].ToString()" or "Request.Query[\"language\"].FirstOrDefault()" => true,
                    "Request.Query[\"language\"]" => chain.Parent is EqualsValueClauseSyntax or ArgumentSyntax
                        || chain.Parent.IsKind(SyntaxKind.CoalesceExpression),
                    _ => false,
                }
            )
            {
                plan.Expression(chain, plan.Mutator + ".Language");
                plan.NeedsMutator = true;
                plan.Warn(
                    chain,
                    $"the request's language query now comes from {plan.Mutator}.Language, the language of the user who moved the process on."
                );
            }
            else
                Read(node, next.Length == 0 ? name : name + "." + next, next != "User");
        }
    }

    private static void Saves(MethodPlan plan, Transition graph, IReadOnlyDictionary<IMethodSymbol, MethodPlan> plans)
    {
        var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        string? Catcher(IMethodSymbol method)
        {
            if (!visited.Add(method))
                return null;
            foreach (var edge in graph.Callers(method).Where(e => plans.ContainsKey(e.From.Method)))
            {
                if (Catches(edge.Call.Syntax))
                    return edge.From.Name;
                if (Catcher(edge.From.Method) is { } name)
                    return name;
            }
            return null;
        }
        var caller = Catcher(plan.Method);
        foreach (var write in plan.Moved.Where(w => w.Writes))
        {
            string? location = Catches(write.Node) ? $"around {write.Member} no longer catches Storage failures" : null;
            if (location == null && caller != null)
                location = $"in {caller} no longer catches Storage failures from {write.Member}";
            if (location != null)
                plan.Warn(
                    write.Node,
                    $"the catch {location}. The mutator saves after the hook returns, and a failed save fails the step. Consider removing the try/catch if it only handled Storage failures."
                );
        }
        if (!plan.Root || !plan.Entry.Service)
            return;
        var failure = plan
            .Body.Operations.OfType<IReturnOperation>()
            .Where(r =>
                Identity.Strip(r.ReturnedValue)
                    is IInvocationOperation { TargetMethod.ContainingType.Name: "ServiceTaskResult" } i
                && i.TargetMethod.Name.StartsWith("Failed", StringComparison.Ordinal)
            )
            .Select(r => r.Syntax.SpanStart)
            .DefaultIfEmpty()
            .Max();
        void CheckAt(MethodPlan source, SyntaxNode? site)
        {
            foreach (var write in source.Moved.Concat(source.Refused).Where(w => w.Writes))
            {
                var node = site ?? write.Node;
                if (node.SpanStart < failure)
                    plan.Warn(
                        node,
                        $"{write.Member} is saved only if the service task succeeds: v9 keeps nothing from an attempt that returns a failure. If it must be stored, return ServiceTaskResult.EndTask with the action the failure leads to."
                    );
            }
        }
        CheckAt(plan, null);
        foreach (var edge in graph.Calls(plan.Method))
            if (plans.TryGetValue(edge.To, out var helper))
                CheckAt(helper, edge.Call.Syntax);
    }
}
