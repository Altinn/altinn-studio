using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

internal enum PipelineStepKind
{
    Stage,
    Send,
    Reply,
    Timeout,
}

/// <summary>
/// What a function passed to a service task composition is now: what it returns, the result types renamed in it,
/// and whether it loses the <c>MailboxClosedReason</c> an <c>onClosed</c> took.
/// </summary>
/// <param name="Parameters">How many parameters the function took, or <c>-1</c> for any.</param>
internal sealed record PipelineStepRole(
    PipelineStepKind Kind,
    string Result,
    IReadOnlyDictionary<string, string> Renames,
    bool UnwrapsConclude,
    bool DropsReason,
    int Parameters
)
{
    /// <summary>A plain stage, whose <c>StageResult</c> ended nothing and carried on.</summary>
    public static readonly PipelineStepRole Stage = new(
        PipelineStepKind.Stage,
        $"Task<{PipelineApiNames.ServiceTaskResult}>",
        Map((PipelineApiNames.StageResult, PipelineApiNames.ServiceTaskResult)),
        false,
        false,
        1
    );

    /// <summary><c>Finally</c>'s work, which already returned <c>ServiceTaskResult</c>.</summary>
    public static readonly PipelineStepRole Final = new(
        PipelineStepKind.Stage,
        $"Task<{PipelineApiNames.ServiceTaskResult}>",
        Map(),
        false,
        false,
        1
    );

    public static readonly PipelineStepRole Send = new(
        PipelineStepKind.Send,
        $"Task<{PipelineApiNames.ServiceTaskResult}>",
        Map((PreviewPipelineApi.ServiceTaskOpeningStageResult, PipelineApiNames.ServiceTaskResult)),
        true,
        false,
        2
    );

    /// <summary><c>HandleReplies</c>' <c>onMessage</c>, which carried on with <c>StageResult.Completed()</c>.</summary>
    public static readonly PipelineStepRole CarryOnReply = new(
        PipelineStepKind.Reply,
        $"Task<{PipelineApiNames.ServiceTaskReplyResult}>",
        Map(
            (PreviewPipelineApi.StageExchangeResult, PipelineApiNames.ServiceTaskReplyResult),
            (PipelineApiNames.StageResult, PipelineApiNames.ServiceTaskReplyResult)
        ),
        false,
        false,
        2
    );

    /// <summary><c>ConcludeOnReplies</c>' <c>onMessage</c>, which ended the task with a <c>ServiceTaskResult</c>.</summary>
    public static readonly PipelineStepRole ConcludingReply = new(
        PipelineStepKind.Reply,
        $"Task<{PipelineApiNames.ServiceTaskReplyResult}>",
        Map((PreviewPipelineApi.ServiceTaskExchangeResult, PipelineApiNames.ServiceTaskReplyResult)),
        false,
        false,
        2
    );

    public static readonly PipelineStepRole CarryOnTimeout = new(
        PipelineStepKind.Timeout,
        $"Task<{PipelineApiNames.ServiceTaskResult}>",
        Map((PipelineApiNames.StageResult, PipelineApiNames.ServiceTaskResult)),
        false,
        true,
        2
    );

    public static readonly PipelineStepRole ConcludingTimeout = new(
        PipelineStepKind.Timeout,
        $"Task<{PipelineApiNames.ServiceTaskResult}>",
        Map(),
        false,
        true,
        2
    );

    /// <summary>Whether anything in a function of this role can change.</summary>
    public bool CanChange => Renames.Count > 0 || UnwrapsConclude || DropsReason;

    /// <summary>The role of a function whose result one of this role returns: the same result, with its own parameters.</summary>
    public PipelineStepRole Callee => this with { DropsReason = false, Parameters = -1 };

    public string Description =>
        Kind switch
        {
            PipelineStepKind.Stage => "stage",
            PipelineStepKind.Send => "send",
            PipelineStepKind.Reply => "reply handler",
            PipelineStepKind.Timeout => PipelineApiNames.OnTimeout,
            _ => throw new InvalidOperationException($"Unknown step kind {Kind}."),
        };

    public string WithArticle => (Kind == PipelineStepKind.Timeout ? "an " : "a ") + Description;

    public string Shape => $"returns {Result}" + (DropsReason ? " and takes only the StageContext" : "");

    public bool RewritesLike(PipelineStepRole other) =>
        UnwrapsConclude == other.UnwrapsConclude
        && DropsReason == other.DropsReason
        && Renames.Count == other.Renames.Count
        && Renames.All(rename => other.Renames.TryGetValue(rename.Key, out var to) && to == rename.Value);

    private static Dictionary<string, string> Map(params (string From, string To)[] renames) =>
        renames.ToDictionary(static rename => rename.From, static rename => rename.To, StringComparer.Ordinal);
}

/// <summary>
/// Ties the functions a service task composition passes as steps to what they are now, and rewrites their result
/// types: a stage's <c>StageResult</c> becomes <c>ServiceTaskResult</c>, a send's
/// <c>ServiceTaskOpeningStageResult</c> does too, with <c>Conclude(result)</c> as the result itself, a reply
/// handler's exchange result becomes <c>ServiceTaskReplyResult</c>, and an <c>onClosed</c> that becomes
/// <c>onTimeout</c> loses its <c>MailboxClosedReason</c>. A method whose result a step returns gets the step's result
/// type too.
/// </summary>
internal sealed class PipelineStepTies(
    IReadOnlyList<PipelineFile> files,
    PipelineHelperResolver resolver,
    PipelineTypeNames names
)
{
    private sealed record Site(PipelineStepFunction Target, PipelineStepRole Role, SyntaxNode Reference, object Owner);

    private readonly List<Site> _sites = [];
    private readonly List<(PipelineFile File, SyntaxNode Node, PipelineStepRole Role)> _unfollowed = [];
    private readonly Dictionary<PipelineStepFunction, PipelineMethodRewriter> _localOwners = [];

    /// <summary>What makes a composition's steps impossible to rewrite in place: an <c>onClosed</c> lambda using its reason.</summary>
    public static IEnumerable<CompositionProblem> Check(
        PipelineMethod method,
        List<(ArgumentSyntax Argument, PipelineStepRole Role)> stepArguments
    )
    {
        foreach (var (argument, role) in stepArguments)
        {
            if (
                role.DropsReason
                && PipelineSyntax.Unwrap(argument.Expression) is AnonymousFunctionExpressionSyntax lambda
                && PipelineSyntax.UsesReason(lambda)
            )
            {
                var site = method.File.At(lambda);
                yield return new CompositionProblem(
                    site,
                    "onClosed",
                    shift =>
                        $"an onClosed at line {shift(site).Line} that uses its MailboxClosedReason, which onTimeout is not given"
                );
            }
        }
    }

    /// <summary>Records the steps of a composition that will be rewritten.</summary>
    public void Add(
        PipelineMethod composition,
        PipelineMethodRewriter rewriter,
        List<(ArgumentSyntax Argument, PipelineStepRole Role)> stepArguments
    )
    {
        foreach (var (argument, role) in stepArguments)
        {
            switch (PipelineSyntax.Unwrap(argument.Expression))
            {
                case AnonymousFunctionExpressionSyntax lambda:
                    if (role.CanChange)
                        rewriter.Steps[lambda] = new PipelineStepRewriter(role, names);

                    foreach (var call in PipelineSyntax.ReturnedCalls(lambda))
                        Follow(composition.File, call, role.Callee, composition, rewriter);

                    break;
                case (IdentifierNameSyntax or MemberAccessExpressionSyntax) and var group:
                    var targets = resolver.ResolveFunction(
                        group,
                        composition.File,
                        parameters => parameters.Parameters.Count == role.Parameters
                    );
                    if (targets is [var target] && (!target.IsLocal || IsWithin(target, composition.Method)))
                    {
                        _sites.Add(new Site(target, role, ReferenceName(group), composition));
                        if (target.IsLocal)
                            _localOwners[target] = rewriter;
                    }
                    else if (role.CanChange)
                    {
                        _unfollowed.Add((composition.File, argument, role));
                    }

                    break;
                default:
                    if (role.CanChange)
                        _unfollowed.Add((composition.File, argument, role));

                    break;
            }
        }
    }

    /// <summary>
    /// Decides which tied functions are rewritten and which are reported, and reports what the compositions pass that
    /// the upgrade cannot follow.
    /// </summary>
    public List<(PipelineFile File, SyntaxNode Node, SyntaxNode Rewritten)> Decide(List<PlannedFinding> findings)
    {
        // Each function a step returns the result of becomes a step's too, under the role of the first site.
        var expanded = new HashSet<PipelineStepFunction>();
        for (var i = 0; i < _sites.Count; i++)
        {
            var site = _sites[i];
            if (expanded.Add(site.Target) && Changes(site.Target, site.Role))
            {
                foreach (var call in PipelineSyntax.ReturnedCalls(site.Target.Declaration))
                    Follow(site.Target.File, call, site.Role.Callee, site.Target, null);
            }
        }

        // A reported function's result is no longer a step's, which can leave a function it calls used elsewhere.
        var blocked = new Dictionary<PipelineStepFunction, PlannedFinding>();
        List<Site> live;
        bool blockedMore;
        do
        {
            live =
            [
                .. _sites.Where(site => site.Owner is not PipelineStepFunction owner || !blocked.ContainsKey(owner)),
            ];
            blockedMore = false;
            foreach (var group in live.GroupBy(static site => site.Target))
            {
                if (!blocked.ContainsKey(group.Key) && Blocked(group.Key, [.. group], live) is { } reason)
                {
                    blocked[group.Key] = reason;
                    blockedMore = true;
                }
            }
        } while (blockedMore);

        var members = new List<(PipelineFile File, SyntaxNode Node, SyntaxNode Rewritten)>();
        var targets = live.GroupBy(static site => site.Target)
            .OrderBy(static group => group.Key.File.Path.Value, StringComparer.Ordinal)
            .ThenBy(static group => group.Key.Declaration.SpanStart);
        foreach (var group in targets)
        {
            var target = group.Key;
            var role = group.First().Role;
            if (blocked.TryGetValue(target, out var reason))
            {
                findings.Add(reason);
                continue;
            }

            if (!Changes(target, role))
                continue;

            var rewriter = new PipelineStepRewriter(role, names);
            if (target.IsLocal)
                _localOwners[target].Steps[target.Declaration] = rewriter;
            else
                members.Add((target.File, target.Declaration, rewriter.Rewrite(target.Declaration)));

            var loc = target.File.At(target.Declaration);
            var member = PipelineSyntax.MemberName(target.Declaration);
            findings.Add(shift =>
                Finding.Changed(
                    "csharp.rewrite.preview.step.update",
                    $"{shift(loc).Format()}: {member} {role.Shape}, as {role.WithArticle} does now.",
                    [loc.Evidence(member)]
                )
            );
        }

        foreach (var (file, node, role) in _unfollowed)
        {
            var loc = file.At(node);
            var article = role.WithArticle;
            findings.Add(shift =>
                Finding.Manual(
                    "csharp.rewrite.preview.step.unknown",
                    $"{shift(loc).Format()}: the {role.Description} passed here is not a lambda or a method the upgrade can find in the app, so it was not changed. "
                        + $"{char.ToUpperInvariant(article[0])}{article[1..]} {role.Shape}.",
                    [loc.Evidence()]
                )
            );
        }

        foreach (var handler in PendingTimeouts())
        {
            if (expanded.Add(handler))
                findings.Add(ReasonRequired(handler));
        }

        return members;
    }

    private void Follow(
        PipelineFile file,
        InvocationExpressionSyntax call,
        PipelineStepRole role,
        object owner,
        PipelineMethodRewriter? rewriter
    )
    {
        var arguments = call.ArgumentList.Arguments.Count;
        if (
            resolver.ResolveFunction(call.Expression, file, parameters => PipelineSyntax.Fits(parameters, arguments))
            is not [var target]
        )
        {
            return;
        }

        // A local function inside a rewritten function is rewritten with it.
        if (target.IsLocal && rewriter is null)
            return;

        _sites.Add(new Site(target, role, ReferenceName(call.Expression), owner));
        if (target.IsLocal && rewriter is not null)
            _localOwners[target] = rewriter;
    }

    /// <summary>
    /// The composition can already be on v9 while the timeout handler still needs its old reason. Resolve the method
    /// group again for reporting only. Never offer a current composition to the preview rewriter.
    /// </summary>
    private IEnumerable<PipelineStepFunction> PendingTimeouts()
    {
        if (names.AppDeclares(PipelineApiNames.Builder) || names.AppDeclares(PreviewPipelineApi.MailboxClosedReason))
            yield break;

        foreach (var method in resolver.Methods)
        {
            foreach (var argument in TimeoutArguments(method))
            {
                var handlers = resolver.ResolveFunction(
                    PipelineSyntax.Unwrap(argument.Expression),
                    method.File,
                    static parameters => parameters.Parameters.Count is 1 or 2
                );
                if (
                    handlers is [var handler]
                    && handler.Parameters.Parameters is [_, { Type: var reason }]
                    && PipelineSyntax.SimpleName(reason) == PreviewPipelineApi.MailboxClosedReason
                    && PipelineSyntax.UsesReason(handler.Declaration)
                )
                {
                    yield return handler;
                }
            }
        }
    }

    private static IEnumerable<ArgumentSyntax> TimeoutArguments(PipelineStepFunction method)
    {
        foreach (var parameter in method.Parameters.Parameters)
        {
            if (
                parameter.Type is not QualifiedNameSyntax type
                || type.Right.Identifier.ValueText != PipelineApiNames.ServiceTaskVariant
                || !PipelineSyntax.IsBuilder(type.Left)
            )
            {
                continue;
            }

            foreach (var call in method.Declaration.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (
                    call.Expression is MemberAccessExpressionSyntax access
                    && access.Name.Identifier.ValueText == PipelineApiNames.ExternalStage
                    && BuilderName(access.Expression) == parameter.Identifier.ValueText
                    && PipelineSyntax.Argument(call, PipelineApiNames.OnTimeout, 3) is { } argument
                )
                {
                    yield return argument;
                }
            }
        }
    }

    private static string? BuilderName(ExpressionSyntax receiver) =>
        PipelineSyntax.Unwrap(receiver) switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax chained }
                when chained.Name.Identifier.ValueText is PipelineApiNames.Stage or PipelineApiNames.ExternalStage =>
                BuilderName(chained.Expression),
            _ => null,
        };

    private static string BlockedStep(PipelinePlace location, string member, string reason, string instead) =>
        $"{location.Format()}: {member} {reason}, so its result type and parameters were not rewritten. {instead}.";

    private static string SharedStep(
        PipelinePlace location,
        string member,
        string sharedMember,
        PipelineStepRole role
    ) =>
        BlockedStep(
            location,
            member,
            $"shares its signature with {sharedMember}",
            $"Make it, and each method that shares its signature, a method that {role.Shape}"
        );

    private static PlannedFinding ReasonRequired(PipelineStepFunction target)
    {
        var loc = target.File.At(target.Declaration);
        var member = PipelineSyntax.MemberName(target.Declaration);
        return shift =>
            Finding.Manual(
                "csharp.rewrite.preview.step.usesReason",
                BlockedStep(
                    shift(loc),
                    member,
                    "uses its MailboxClosedReason, which onTimeout is not given",
                    $"Make it a method that {PipelineStepRole.ConcludingTimeout.Shape}: onTimeout runs when the timeout passes"
                ),
                [loc.Evidence(member)]
            );
    }

    private PlannedFinding? Blocked(PipelineStepFunction target, List<Site> sites, List<Site> live)
    {
        var first = sites[0].Role;
        if (sites.FirstOrDefault(site => !site.Role.RewritesLike(first)) is { } other)
        {
            if (!sites.Any(site => Changes(target, site.Role)))
                return null;

            var loc = target.File.At(target.Declaration);
            var member = PipelineSyntax.MemberName(target.Declaration);
            var otherRole = other.Role;
            return shift =>
                Finding.Manual(
                    "csharp.rewrite.preview.step.multipleRoles",
                    BlockedStep(
                        shift(loc),
                        member,
                        $"is both {first.WithArticle} and {otherRole.WithArticle}, which return different results",
                        $"Give each its own method: {first.WithArticle} {first.Shape}, and {otherRole.WithArticle} {otherRole.Shape}"
                    ),
                    [loc.Evidence(member)]
                );
        }

        if (!Changes(target, first))
            return null;

        var references = live.Where(site => site.Target == target).Select(static site => site.Reference).ToHashSet();
        if (OtherReference(target, references) is { } elsewhere)
        {
            var loc = target.File.At(target.Declaration);
            var member = PipelineSyntax.MemberName(target.Declaration);
            var targetName = target.Name;
            return shift =>
                Finding.Manual(
                    "csharp.rewrite.preview.step.otherUse",
                    BlockedStep(
                        shift(loc),
                        member,
                        $"is {first.WithArticle} and is also used at {shift(elsewhere).Format()}, where the upgrade cannot follow it",
                        $"Give the {first.Description} a method of its own that {first.Shape}"
                    ),
                    [.. new[] { loc.Evidence(member), elsewhere.Evidence(targetName) }.Distinct()]
                );
        }

        if (first.DropsReason && PipelineSyntax.UsesReason(target.Declaration))
            return ReasonRequired(target);

        return SharedSignature(target, first);
    }

    /// <summary>
    /// What else declares the method's signature, which a rewrite of the method alone would break: the method it
    /// overrides, the overrides of an abstract or virtual method, or an interface of the app's that its type
    /// implements with it. <c>null</c> when nothing does.
    /// </summary>
    private PlannedFinding? SharedSignature(PipelineStepFunction target, PipelineStepRole role)
    {
        if (target.Declaration is not MethodDeclarationSyntax method)
            return null;

        var loc = target.File.At(target.Declaration);
        var member = PipelineSyntax.MemberName(target.Declaration);
        if (method.Modifiers.Any(SyntaxKind.OverrideKeyword))
        {
            return shift =>
                Finding.Manual(
                    "csharp.rewrite.preview.step.override",
                    SharedStep(shift(loc), member, "the method it overrides", role),
                    [loc.Evidence(member)]
                );
        }

        if (method.Modifiers.Any(SyntaxKind.AbstractKeyword))
        {
            return shift =>
                Finding.Manual(
                    "csharp.rewrite.preview.step.abstract",
                    SharedStep(shift(loc), member, "its overrides", role),
                    [loc.Evidence(member)]
                );
        }

        var sameName = files
            .SelectMany(static file =>
                file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>().Select(other => (file, other))
            )
            .Where(pair => pair.other.Identifier.ValueText == target.Name)
            .ToList();
        if (method.Modifiers.Any(SyntaxKind.VirtualKeyword))
        {
            foreach (
                var (file, other) in sameName.Where(static pair => pair.other.Modifiers.Any(SyntaxKind.OverrideKeyword))
            )
            {
                var overrideLoc = file.At(other);
                var overrideMember = PipelineSyntax.MemberName(other);
                return shift =>
                    Finding.Manual(
                        "csharp.rewrite.preview.step.overridden",
                        SharedStep(shift(loc), member, $"its override at {shift(overrideLoc).Format()}", role),
                        [.. new[] { loc.Evidence(member), overrideLoc.Evidence(overrideMember) }.Distinct()]
                    );
            }
        }

        var bases = ImplementedTypeNames(method.Parent as TypeDeclarationSyntax);
        foreach (var (file, other) in sameName)
        {
            if (other.Parent is InterfaceDeclarationSyntax owner && bases.Contains(owner.Identifier.ValueText))
            {
                var interfaceLoc = file.At(other);
                var interfaceName = owner.Identifier.ValueText;
                return shift =>
                    Finding.Manual(
                        "csharp.rewrite.preview.step.interface",
                        SharedStep(shift(loc), member, $"{interfaceName}, which its type implements", role),
                        [.. new[] { loc.Evidence(member), interfaceLoc.Evidence(interfaceName) }.Distinct()]
                    );
            }
        }

        return null;
    }

    /// <summary>
    /// The names a type's base lists reach: those of every partial part of it, and through them those of the app's
    /// own types, so that an interface listed on another part, or inherited by a listed one, counts too.
    /// </summary>
    private HashSet<string> ImplementedTypeNames(TypeDeclarationSyntax? type)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        if (type is null)
            return reached;

        var declarations = files
            .SelectMany(static file => file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            .ToList();
        IEnumerable<TypeDeclarationSyntax> parts = type.Modifiers.Any(SyntaxKind.PartialKeyword)
            ? declarations.Where(other =>
                other.Identifier.ValueText == type.Identifier.ValueText
                && other.Modifiers.Any(SyntaxKind.PartialKeyword)
            )
            : [type];
        var pending = new Queue<string>(parts.SelectMany(BaseNames));
        while (pending.TryDequeue(out var name))
        {
            if (!reached.Add(name))
                continue;

            foreach (var declared in declarations.Where(other => other.Identifier.ValueText == name))
            {
                foreach (var inherited in BaseNames(declared))
                    pending.Enqueue(inherited);
            }
        }

        return reached;
    }

    private static IEnumerable<string> BaseNames(TypeDeclarationSyntax type) =>
        (type.BaseList?.Types ?? default)
            .Select(static baseType =>
                PipelineSyntax.SimpleName(baseType.Type) ?? (baseType.Type as GenericNameSyntax)?.Identifier.ValueText
            )
            .OfType<string>();

    private bool Changes(PipelineStepFunction target, PipelineStepRole role) =>
        role.CanChange
        && !new PipelineStepRewriter(role, names)
            .Rewrite(target.Declaration)
            .IsEquivalentTo(target.Declaration, topLevel: false);

    private PipelinePlace? OtherReference(PipelineStepFunction target, HashSet<SyntaxNode> references)
    {
        IEnumerable<(PipelineFile File, SyntaxNode Scope)> scopes = target.IsLocal
            ? [(target.File, target.Declaration.Ancestors().OfType<MemberDeclarationSyntax>().First())]
            : files.Select(static file => (file, (SyntaxNode)file.Root));
        foreach (var (file, scope) in scopes)
        {
            foreach (var name in scope.DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (
                    name.Identifier.ValueText == target.Name
                    && !references.Contains(name)
                    && !IsInNameof(name)
                    && !ResolvesElsewhere(name, file, target)
                )
                {
                    return file.At(name);
                }
            }
        }

        return null;
    }

    private bool ResolvesElsewhere(IdentifierNameSyntax name, PipelineFile file, PipelineStepFunction target)
    {
        ExpressionSyntax expression =
            name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
        int? arguments =
            expression.Parent is InvocationExpressionSyntax call && call.Expression == expression
                ? call.ArgumentList.Arguments.Count
                : null;
        var found = resolver.ResolveFunction(
            expression,
            file,
            parameters => arguments is not { } count || PipelineSyntax.Fits(parameters, count)
        );
        return found.Count > 0 && !found.Any(function => function.Declaration == target.Declaration);
    }

    private static bool IsWithin(PipelineStepFunction local, SyntaxNode method) =>
        local.Declaration.Ancestors().Contains(method);

    private static bool IsInNameof(SyntaxNode node) =>
        node.Ancestors()
            .OfType<InvocationExpressionSyntax>()
            .Any(static call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

    private static SyntaxNode ReferenceName(ExpressionSyntax expression) =>
        expression is MemberAccessExpressionSyntax access ? access.Name : expression;
}

/// <summary>
/// Rewrites one function passed as a step: renames its role's result types where they name the Altinn ones, unwraps
/// <c>Conclude(result)</c> in a send, and drops an <c>onClosed</c>'s reason.
/// </summary>
internal sealed class PipelineStepRewriter(PipelineStepRole role, PipelineTypeNames names) : CSharpSyntaxRewriter
{
    public SyntaxNode Rewrite(SyntaxNode function)
    {
        var rewritten =
            Visit(function) ?? throw new InvalidOperationException($"Rewriting removed a {function.Kind()}.");
        return role.DropsReason ? WithoutReason(rewritten) : rewritten;
    }

    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) =>
        role.Renames.TryGetValue(node.Identifier.ValueText, out var renamed)
        && PipelineSyntax.IsTypeReference(node)
        && names.IsAltinn(node)
            ? node.WithIdentifier(SyntaxFactory.Identifier(renamed).WithTriviaFrom(node.Identifier))
            : base.VisitIdentifierName(node);

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        if (
            role.UnwrapsConclude
            && node
                is {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "Conclude",
                        Expression: var receiver,
                    },
                    ArgumentList.Arguments: [{ RefKindKeyword.RawKind: (int)SyntaxKind.None } result],
                }
            && PipelineSyntax.NamesAltinnType(receiver, PreviewPipelineApi.ServiceTaskOpeningStageResult, names)
        )
        {
            return (Visit(result.Expression) ?? result.Expression).WithTriviaFrom(node);
        }

        return base.VisitInvocationExpression(node);
    }

    /// <summary>The function without its second parameter. A lambda of two untyped parameters becomes a lambda of one.</summary>
    private static SyntaxNode WithoutReason(SyntaxNode function) =>
        function switch
        {
            MethodDeclarationSyntax method => method.WithParameterList(WithoutSecond(method.ParameterList)),
            LocalFunctionStatementSyntax local => local.WithParameterList(WithoutSecond(local.ParameterList)),
            ParenthesizedLambdaExpressionSyntax
            {
                ReturnType: null,
                ParameterList: { Parameters: [var first, _] } list,
            } lambda when first is { Type: null, Modifiers.Count: 0, AttributeLists.Count: 0 } =>
                SyntaxFactory.SimpleLambdaExpression(
                    lambda.AttributeLists,
                    lambda.Modifiers,
                    first
                        .WithLeadingTrivia(list.OpenParenToken.LeadingTrivia)
                        .WithTrailingTrivia(list.CloseParenToken.TrailingTrivia),
                    lambda.ArrowToken,
                    lambda.Block,
                    lambda.ExpressionBody
                ),
            ParenthesizedLambdaExpressionSyntax lambda => lambda.WithParameterList(WithoutSecond(lambda.ParameterList)),
            AnonymousMethodExpressionSyntax { ParameterList: { } list } anonymous => anonymous.WithParameterList(
                WithoutSecond(list)
            ),
            _ => function,
        };

    private static ParameterListSyntax WithoutSecond(ParameterListSyntax list) =>
        list.Parameters is [var first, var second]
            ? list.WithParameters(
                SyntaxFactory.SingletonSeparatedList(first.WithTrailingTrivia(second.GetTrailingTrivia()))
            )
            : list;
}
