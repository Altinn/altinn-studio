using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

internal sealed partial class PreviewPipelineMigration
{
    /// <summary>
    /// What a function passed to a service task composition is now: what it returns, the result types renamed in it,
    /// and whether it loses the <c>MailboxClosedReason</c> an <c>onClosed</c> took.
    /// </summary>
    /// <param name="Parameters">How many parameters the function took, or <c>-1</c> for any.</param>
    private sealed record StepRole(
        PipelineStepKind Kind,
        string Result,
        IReadOnlyDictionary<string, string> Renames,
        bool UnwrapsConclude,
        bool DropsReason,
        int Parameters
    )
    {
        /// <summary>
        /// A plain stage, whose <c>StageResult</c> ended nothing and carried on.
        /// </summary>
        public static readonly StepRole Stage = new(
            PipelineStepKind.Stage,
            $"Task<{PipelineApi.ServiceTaskResult}>",
            Map((PipelineApi.StageResult, PipelineApi.ServiceTaskResult)),
            false,
            false,
            1
        );

        /// <summary>
        /// <c>Finally</c>'s work, which already returned <c>ServiceTaskResult</c>.
        /// </summary>
        public static readonly StepRole Final = new(
            PipelineStepKind.Stage,
            $"Task<{PipelineApi.ServiceTaskResult}>",
            Map(),
            false,
            false,
            1
        );

        public static readonly StepRole Send = new(
            PipelineStepKind.Send,
            $"Task<{PipelineApi.ServiceTaskResult}>",
            Map((PreviewApi.ServiceTaskOpeningStageResult, PipelineApi.ServiceTaskResult)),
            true,
            false,
            2
        );

        /// <summary>
        /// <c>HandleReplies</c>' <c>onMessage</c>, which carried on with <c>StageResult.Completed()</c>.
        /// </summary>
        public static readonly StepRole CarryOnReply = new(
            PipelineStepKind.Reply,
            $"Task<{PipelineApi.ServiceTaskReplyResult}>",
            Map(
                (PreviewApi.StageExchangeResult, PipelineApi.ServiceTaskReplyResult),
                (PipelineApi.StageResult, PipelineApi.ServiceTaskReplyResult)
            ),
            false,
            false,
            2
        );

        /// <summary>
        /// <c>ConcludeOnReplies</c>' <c>onMessage</c>, which ended the task with a <c>ServiceTaskResult</c>.
        /// </summary>
        public static readonly StepRole ConcludingReply = new(
            PipelineStepKind.Reply,
            $"Task<{PipelineApi.ServiceTaskReplyResult}>",
            Map((PreviewApi.ServiceTaskExchangeResult, PipelineApi.ServiceTaskReplyResult)),
            false,
            false,
            2
        );

        public static readonly StepRole CarryOnTimeout = new(
            PipelineStepKind.Timeout,
            $"Task<{PipelineApi.ServiceTaskResult}>",
            Map((PipelineApi.StageResult, PipelineApi.ServiceTaskResult)),
            false,
            true,
            2
        );

        public static readonly StepRole ConcludingTimeout = new(
            PipelineStepKind.Timeout,
            $"Task<{PipelineApi.ServiceTaskResult}>",
            Map(),
            false,
            true,
            2
        );

        /// <summary>
        /// Whether anything in a function of this role can change.
        /// </summary>
        public bool CanChange => Renames.Count > 0 || UnwrapsConclude || DropsReason;

        /// <summary>
        /// The role of a function whose result one of this role returns: the same result, with its own parameters.
        /// </summary>
        public StepRole Callee => this with { DropsReason = false, Parameters = -1 };

        public string Description =>
            Kind switch
            {
                PipelineStepKind.Stage => "stage",
                PipelineStepKind.Send => "send",
                PipelineStepKind.Reply => "reply handler",
                PipelineStepKind.Timeout => PipelineApi.OnTimeout,
                _ => throw new InvalidOperationException($"Unknown step kind {Kind}."),
            };

        public string WithArticle => (Kind == PipelineStepKind.Timeout ? "an " : "a ") + Description;

        public string Shape => $"returns {Result}" + (DropsReason ? " and takes only the StageContext" : "");

        public bool RewritesLike(StepRole other) =>
            UnwrapsConclude == other.UnwrapsConclude
            && DropsReason == other.DropsReason
            && Renames.Count == other.Renames.Count
            && Renames.All(rename => other.Renames.TryGetValue(rename.Key, out var to) && to == rename.Value);

        private static Dictionary<string, string> Map(params (string From, string To)[] renames) =>
            renames.ToDictionary(static rename => rename.From, static rename => rename.To, StringComparer.Ordinal);
    }

    /// <summary>
    /// A method or local function of the app that a composition can pass as a step.
    /// </summary>
    private sealed class StepFunction(ScannedCSharpFile file, SyntaxNode declaration)
    {
        public ScannedCSharpFile File { get; } = file;

        /// <summary>
        /// A <see cref="MethodDeclarationSyntax"/> or a <see cref="LocalFunctionStatementSyntax"/>.
        /// </summary>
        public SyntaxNode Declaration { get; } = declaration;

        public bool IsLocal => Declaration is LocalFunctionStatementSyntax;

        public string Name =>
            Declaration switch
            {
                MethodDeclarationSyntax method => method.Identifier.ValueText,
                LocalFunctionStatementSyntax local => local.Identifier.ValueText,
                _ => "",
            };

        public ParameterListSyntax Parameters =>
            Declaration switch
            {
                MethodDeclarationSyntax method => method.ParameterList,
                LocalFunctionStatementSyntax local => local.ParameterList,
                _ => SyntaxFactory.ParameterList(),
            };
    }

    /// <summary>
    /// Ties the functions a service task composition passes as steps to what they are now, and rewrites their result
    /// types: a stage's <c>StageResult</c> becomes <c>ServiceTaskResult</c>, a send's
    /// <c>ServiceTaskOpeningStageResult</c> does too, with <c>Conclude(result)</c> as the result itself, a reply
    /// handler's exchange result becomes <c>ServiceTaskReplyResult</c>, and an <c>onClosed</c> that becomes
    /// <c>onTimeout</c> loses its <c>MailboxClosedReason</c>. A method whose result a step returns, as in
    /// <c>return Answer(reply);</c>, gets the step's result type too.
    /// </summary>
    /// <remarks>
    /// A lambda is part of its composition, which is reported when the lambda uses the reason. A method is rewritten
    /// only when nothing else uses it that the upgrade cannot tell apart, such as a lifecycle stage, when it is one
    /// kind of step, and when an <c>onClosed</c> does not use its reason; otherwise it is reported, and so is a step
    /// that is neither a lambda nor a method the upgrade finds.
    /// </remarks>
    private sealed class StepTies(IReadOnlyList<ScannedCSharpFile> files, HelperResolver resolver, TypeNames names)
    {
        /// <summary>
        /// A use of a function as a step, or as what a step returns.
        /// </summary>
        /// <param name="Reference">The name that refers to the function there.</param>
        /// <param name="Owner">The composition, or the function whose result it returns.</param>
        private sealed record Site(StepFunction Target, StepRole Role, SyntaxNode Reference, object Owner);

        private readonly List<Site> _sites = [];
        private readonly List<(ScannedCSharpFile File, SyntaxNode Node, StepRole Role)> _unfollowed = [];
        private readonly Dictionary<StepFunction, MethodRewriter> _localOwners = [];

        /// <summary>
        /// What makes a composition's steps impossible to rewrite in place: an <c>onClosed</c> lambda that uses its
        /// reason.
        /// </summary>
        public static IEnumerable<CompositionProblem> Check(
            PipelineMethod method,
            List<(ArgumentSyntax Argument, StepRole Role)> stepArguments
        )
        {
            foreach (var (argument, role) in stepArguments)
            {
                if (
                    role.DropsReason
                    && Unwrap(argument.Expression) is AnonymousFunctionExpressionSyntax lambda
                    && UsesReason(lambda)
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

        /// <summary>
        /// Records the steps of a composition that will be rewritten.
        /// </summary>
        public void Add(
            PipelineMethod composition,
            MethodRewriter rewriter,
            List<(ArgumentSyntax Argument, StepRole Role)> stepArguments
        )
        {
            foreach (var (argument, role) in stepArguments)
            {
                switch (Unwrap(argument.Expression))
                {
                    case AnonymousFunctionExpressionSyntax lambda:
                        if (role.CanChange)
                        {
                            rewriter.Steps[lambda] = new StepRewriter(role, names);
                        }

                        foreach (var call in ReturnedCalls(lambda))
                        {
                            Follow(composition.File, call, role.Callee, composition, rewriter);
                        }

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
                            {
                                _localOwners[target] = rewriter;
                            }
                        }
                        else if (role.CanChange)
                        {
                            _unfollowed.Add((composition.File, argument, role));
                        }

                        break;
                    default:
                        if (role.CanChange)
                        {
                            _unfollowed.Add((composition.File, argument, role));
                        }

                        break;
                }
            }
        }

        /// <summary>
        /// Ties the app function that a step returns the result of, when the upgrade finds exactly one.
        /// </summary>
        private void Follow(
            ScannedCSharpFile file,
            InvocationExpressionSyntax call,
            StepRole role,
            object owner,
            MethodRewriter? rewriter
        )
        {
            var arguments = call.ArgumentList.Arguments.Count;
            if (
                resolver.ResolveFunction(call.Expression, file, parameters => Fits(parameters, arguments))
                is not [var target]
            )
            {
                return;
            }

            // A local function inside a rewritten function is rewritten with it.
            if (target.IsLocal && rewriter is null)
            {
                return;
            }

            _sites.Add(new Site(target, role, ReferenceName(call.Expression), owner));
            if (target.IsLocal && rewriter is not null)
            {
                _localOwners[target] = rewriter;
            }
        }

        /// <summary>
        /// Decides which tied functions are rewritten and which are reported, and reports what the compositions pass
        /// that the upgrade cannot follow.
        /// </summary>
        /// <remarks>
        /// A reported function stays visible to the renames, the report of what is left of the previews' API,
        /// and the converted <c>ExternalStage</c> handler check on rerun, so running the upgrade again after
        /// its composition is migrated reports only the remaining unresolved items.
        /// </remarks>
        public List<(ScannedCSharpFile File, SyntaxNode Node, SyntaxNode Rewritten)> Decide(
            List<PlannedFinding> findings
        )
        {
            // Each function a step returns the result of becomes a step's too, under the role of the first site.
            var expanded = new HashSet<StepFunction>();
            for (var i = 0; i < _sites.Count; i++)
            {
                var site = _sites[i];
                if (expanded.Add(site.Target) && Changes(site.Target, site.Role))
                {
                    foreach (var call in ReturnedCalls(site.Target.Declaration))
                    {
                        Follow(site.Target.File, call, site.Role.Callee, site.Target, null);
                    }
                }
            }

            // A reported function's result is no longer a step's, which can leave a function it calls used elsewhere.
            var blocked = new Dictionary<StepFunction, PlannedFinding>();
            List<Site> live;
            bool blockedMore;
            do
            {
                live = [.. _sites.Where(site => site.Owner is not StepFunction owner || !blocked.ContainsKey(owner))];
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

            var members = new List<(ScannedCSharpFile File, SyntaxNode Node, SyntaxNode Rewritten)>();
            var targets = live.GroupBy(static site => site.Target)
                .OrderBy(static group => group.Key.File.RelativePath, StringComparer.Ordinal)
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
                {
                    continue;
                }

                var rewriter = new StepRewriter(role, names);
                if (target.IsLocal)
                {
                    _localOwners[target].Steps[target.Declaration] = rewriter;
                }
                else
                {
                    members.Add((target.File, target.Declaration, rewriter.Rewrite(target.Declaration)));
                }

                var loc = target.File.At(target.Declaration);
                var member = MemberName(target.Declaration);
                findings.Add(shift =>
                    UpgradeFinding.Changed(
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
                    UpgradeFinding.Manual(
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
                {
                    findings.Add(ReasonRequired(handler));
                }
            }

            return members;
        }

        /// <summary>
        /// The composition can already be on v9 while the timeout handler still needs its old reason. Resolve the
        /// method group again for reporting only. Never offer a current composition to the preview rewriter.
        /// </summary>
        private IEnumerable<StepFunction> PendingTimeouts()
        {
            if (names.AppDeclares(PipelineApi.Builder) || names.AppDeclares(PreviewApi.MailboxClosedReason))
            {
                yield break;
            }

            foreach (var method in resolver.Methods)
            {
                foreach (var argument in TimeoutArguments(method))
                {
                    var handlers = resolver.ResolveFunction(
                        Unwrap(argument.Expression),
                        method.File,
                        static parameters => parameters.Parameters.Count is 1 or 2
                    );
                    if (
                        handlers is [var handler]
                        && handler.Parameters.Parameters is [_, { Type: var reason }]
                        && SimpleName(reason) == PreviewApi.MailboxClosedReason
                        && UsesReason(handler.Declaration)
                    )
                    {
                        yield return handler;
                    }
                }
            }
        }

        private static IEnumerable<ArgumentSyntax> TimeoutArguments(StepFunction method)
        {
            foreach (var parameter in method.Parameters.Parameters)
            {
                if (
                    parameter.Type is not QualifiedNameSyntax type
                    || type.Right.Identifier.ValueText != PipelineApi.ServiceTaskVariant
                    || !IsBuilder(type.Left)
                )
                {
                    continue;
                }

                foreach (var call in method.Declaration.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (
                        call.Expression is MemberAccessExpressionSyntax access
                        && access.Name.Identifier.ValueText == PipelineApi.ExternalStage
                        && BuilderName(access.Expression) == parameter.Identifier.ValueText
                        && Argument(call, PipelineApi.OnTimeout, 3) is { } argument
                    )
                    {
                        yield return argument;
                    }
                }
            }
        }

        private static string? BuilderName(ExpressionSyntax receiver) =>
            Unwrap(receiver) switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax chained }
                    when chained.Name.Identifier.ValueText is PipelineApi.Stage or PipelineApi.ExternalStage =>
                    BuilderName(chained.Expression),
                _ => null,
            };

        private static string BlockedStep(CSharpLocation location, string member, string reason, string instead) =>
            $"{location.Format()}: {member} {reason}, so its result type and parameters were not rewritten. {instead}.";

        private static string SharedStep(CSharpLocation location, string member, string sharedMember, StepRole role) =>
            BlockedStep(
                location,
                member,
                $"shares its signature with {sharedMember}",
                $"Make it, and each method that shares its signature, a method that {role.Shape}"
            );

        private static PlannedFinding ReasonRequired(StepFunction target)
        {
            var loc = target.File.At(target.Declaration);
            var member = MemberName(target.Declaration);
            return shift =>
                UpgradeFinding.Manual(
                    "csharp.rewrite.preview.step.usesReason",
                    BlockedStep(
                        shift(loc),
                        member,
                        "uses its MailboxClosedReason, which onTimeout is not given",
                        $"Make it a method that {StepRole.ConcludingTimeout.Shape}: onTimeout runs when the timeout passes"
                    ),
                    [loc.Evidence(member)]
                );
        }

        /// <summary>
        /// Why the function cannot be rewritten for its sites, or <c>null</c> when it can or need not be.
        /// </summary>
        private PlannedFinding? Blocked(StepFunction target, List<Site> sites, List<Site> live)
        {
            var first = sites[0].Role;
            if (sites.FirstOrDefault(site => !site.Role.RewritesLike(first)) is { } other)
            {
                if (!sites.Any(site => Changes(target, site.Role)))
                {
                    return null;
                }

                var loc = target.File.At(target.Declaration);
                var member = MemberName(target.Declaration);
                var otherRole = other.Role;
                return shift =>
                    UpgradeFinding.Manual(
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
            {
                return null;
            }

            var references = live.Where(site => site.Target == target)
                .Select(static site => site.Reference)
                .ToHashSet();
            if (OtherReference(target, references) is { } elsewhere)
            {
                var loc = target.File.At(target.Declaration);
                var member = MemberName(target.Declaration);
                var targetName = target.Name;
                return shift =>
                    UpgradeFinding.Manual(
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

            if (first.DropsReason && UsesReason(target.Declaration))
            {
                return ReasonRequired(target);
            }

            return SharedSignature(target, first);
        }

        /// <summary>
        /// What else declares the method's signature, which a rewrite of the method alone would break: the method it
        /// overrides, the overrides of an abstract or virtual method, or an interface of the app's that its type
        /// implements with it. <c>null</c> when nothing does.
        /// </summary>
        private PlannedFinding? SharedSignature(StepFunction target, StepRole role)
        {
            if (target.Declaration is not MethodDeclarationSyntax method)
            {
                return null;
            }

            var loc = target.File.At(target.Declaration);
            var member = MemberName(target.Declaration);
            if (method.Modifiers.Any(SyntaxKind.OverrideKeyword))
            {
                return shift =>
                    UpgradeFinding.Manual(
                        "csharp.rewrite.preview.step.override",
                        SharedStep(shift(loc), member, "the method it overrides", role),
                        [loc.Evidence(member)]
                    );
            }

            if (method.Modifiers.Any(SyntaxKind.AbstractKeyword))
            {
                return shift =>
                    UpgradeFinding.Manual(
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
                    var (file, other) in sameName.Where(static pair =>
                        pair.other.Modifiers.Any(SyntaxKind.OverrideKeyword)
                    )
                )
                {
                    var overrideLoc = file.At(other);
                    var overrideMember = MemberName(other);
                    return shift =>
                        UpgradeFinding.Manual(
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
                        UpgradeFinding.Manual(
                            "csharp.rewrite.preview.step.interface",
                            SharedStep(shift(loc), member, $"{interfaceName}, which its type implements", role),
                            [.. new[] { loc.Evidence(member), interfaceLoc.Evidence(interfaceName) }.Distinct()]
                        );
                }
            }

            return null;
        }

        /// <summary>
        /// The names a type's base lists reach: those of every partial part of it, and through them those of the
        /// app's own types, so that an interface listed on another part, or inherited by a listed one, counts too.
        /// Parts and types are matched by name alone, which can only report more.
        /// </summary>
        private HashSet<string> ImplementedTypeNames(TypeDeclarationSyntax? type)
        {
            var reached = new HashSet<string>(StringComparer.Ordinal);
            if (type is null)
            {
                return reached;
            }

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
                {
                    continue;
                }

                foreach (var declared in declarations.Where(other => other.Identifier.ValueText == name))
                {
                    foreach (var inherited in BaseNames(declared))
                    {
                        pending.Enqueue(inherited);
                    }
                }
            }

            return reached;
        }

        private static IEnumerable<string> BaseNames(TypeDeclarationSyntax type) =>
            (type.BaseList?.Types ?? default)
                .Select(static baseType =>
                    SimpleName(baseType.Type) ?? (baseType.Type as GenericNameSyntax)?.Identifier.ValueText
                )
                .OfType<string>();

        private bool Changes(StepFunction target, StepRole role) =>
            role.CanChange
            && !new StepRewriter(role, names)
                .Rewrite(target.Declaration)
                .IsEquivalentTo(target.Declaration, topLevel: false);

        /// <summary>
        /// Where else the app names the function, other than at its sites: a name that the upgrade cannot resolve to
        /// another function.
        /// </summary>
        private CSharpLocation? OtherReference(StepFunction target, HashSet<SyntaxNode> references)
        {
            IEnumerable<(ScannedCSharpFile File, SyntaxNode Scope)> scopes = target.IsLocal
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

        private bool ResolvesElsewhere(IdentifierNameSyntax name, ScannedCSharpFile file, StepFunction target)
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
                parameters => arguments is not { } count || Fits(parameters, count)
            );
            return found.Count > 0 && !found.Any(function => function.Declaration == target.Declaration);
        }

        private static bool IsWithin(StepFunction local, SyntaxNode method) =>
            local.Declaration.Ancestors().Contains(method);

        private static bool IsInNameof(SyntaxNode node) =>
            node.Ancestors()
                .OfType<InvocationExpressionSyntax>()
                .Any(static call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" });

        private static SyntaxNode ReferenceName(ExpressionSyntax expression) =>
            expression is MemberAccessExpressionSyntax access ? access.Name : expression;
    }

    /// <summary>
    /// Whether a method can take this many arguments.
    /// </summary>
    private static bool Fits(ParameterListSyntax parameterList, int arguments)
    {
        var parameters = parameterList.Parameters;
        if (parameters.Any(static p => p.Modifiers.Any(SyntaxKind.ParamsKeyword)))
        {
            return arguments >= parameters.Count - 1;
        }

        return arguments >= parameters.Count(static p => p.Default is null) && arguments <= parameters.Count;
    }

    /// <summary>
    /// The calls whose result a function returns: <c>return Answer(reply);</c>, <c>=> await Answer(reply)</c>.
    /// </summary>
    private static IEnumerable<InvocationExpressionSyntax> ReturnedCalls(SyntaxNode function)
    {
        IEnumerable<ExpressionSyntax?> returned = function switch
        {
            MethodDeclarationSyntax { ExpressionBody: { } arrow } => [arrow.Expression],
            LocalFunctionStatementSyntax { ExpressionBody: { } arrow } => [arrow.Expression],
            AnonymousFunctionExpressionSyntax { ExpressionBody: { } body } => [body],
            _ => function
                .DescendantNodes()
                .OfType<ReturnStatementSyntax>()
                .Where(statement => OwningFunction(statement) == function)
                .Select(static statement => statement.Expression),
        };
        foreach (var expression in returned.OfType<ExpressionSyntax>())
        {
            var value = Unwrap(expression);
            if (value is AwaitExpressionSyntax awaited)
            {
                value = Unwrap(awaited.Expression);
            }

            if (
                value is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConfigureAwait" } configured,
                }
            )
            {
                value = Unwrap(configured.Expression);
            }

            if (
                value is InvocationExpressionSyntax
                {
                    Expression: SimpleNameSyntax or MemberAccessExpressionSyntax
                } call
            )
            {
                yield return call;
            }
        }
    }

    /// <summary>
    /// Whether an <c>onClosed</c> uses its <c>MailboxClosedReason</c>, its second parameter.
    /// </summary>
    private static bool UsesReason(SyntaxNode function)
    {
        var (parameters, body) = function switch
        {
            MethodDeclarationSyntax method => (method.ParameterList, (SyntaxNode?)method.Body ?? method.ExpressionBody),
            LocalFunctionStatementSyntax local => (
                local.ParameterList,
                (SyntaxNode?)local.Body ?? local.ExpressionBody
            ),
            ParenthesizedLambdaExpressionSyntax lambda => (lambda.ParameterList, lambda.Body),
            AnonymousMethodExpressionSyntax { ParameterList: { } list } anonymous => (list, anonymous.Body),
            _ => (null, null),
        };
        if (parameters?.Parameters is not [var first, var reason] || body is null)
        {
            return false;
        }

        // Two discards in a lambda cannot be named.
        var name = reason.Identifier.ValueText;
        if (function is AnonymousFunctionExpressionSyntax && name == "_" && first.Identifier.ValueText == "_")
        {
            return false;
        }

        return body.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(identifier => identifier.Identifier.ValueText == name);
    }

    /// <summary>
    /// Rewrites one function passed as a step: renames its role's result types where they name the Altinn ones,
    /// unwraps <c>Conclude(result)</c> in a send, and drops an <c>onClosed</c>'s reason.
    /// </summary>
    private sealed class StepRewriter(StepRole role, TypeNames names) : CSharpSyntaxRewriter
    {
        public SyntaxNode Rewrite(SyntaxNode function)
        {
            var rewritten =
                Visit(function) ?? throw new InvalidOperationException($"Rewriting removed a {function.Kind()}.");
            return role.DropsReason ? WithoutReason(rewritten) : rewritten;
        }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) =>
            role.Renames.TryGetValue(node.Identifier.ValueText, out var renamed)
            && IsTypeReference(node)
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
                && NamesAltinnType(receiver, PreviewApi.ServiceTaskOpeningStageResult, names)
            )
            {
                return (Visit(result.Expression) ?? result.Expression).WithTriviaFrom(node);
            }

            return base.VisitInvocationExpression(node);
        }

        /// <summary>
        /// The function without its second parameter. A lambda of two untyped parameters becomes a lambda of one.
        /// </summary>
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
                ParenthesizedLambdaExpressionSyntax lambda => lambda.WithParameterList(
                    WithoutSecond(lambda.ParameterList)
                ),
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
}
