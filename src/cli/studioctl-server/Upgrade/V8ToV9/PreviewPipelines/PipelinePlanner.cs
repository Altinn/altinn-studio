using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

internal delegate Finding PlannedFinding(Func<PipelinePlace, PipelinePlace> shift);

/// <summary>
/// Plans how each method taking or returning the previews' <c>PipelineBuilder</c> is rewritten, or collects every
/// reason it must be left as it is.
/// </summary>
internal static partial class PipelinePlanner
{
    private static readonly string[] _phases = ["Start", "End", "Abandon"];

    public static bool TakesOrReturnsBuilder(MethodDeclarationSyntax method) =>
        PipelineSyntax.IsBuilder(method.ReturnType)
        || method.ParameterList.Parameters.Any(static parameter => PipelineSyntax.IsBuilder(parameter.Type));

    public static PipelineRole RoleOf(MethodDeclarationSyntax method)
    {
        if (
            method.ParameterList.Parameters is not [{ Type: var parameterType }]
            || !PipelineSyntax.IsBuilder(parameterType)
        )
            return PipelineRole.Helper;

        var name = method.Identifier.ValueText;
        if (
            name == PipelineApiNames.DefineExecute
            && PipelineSyntax.SimpleName(method.ReturnType) == PreviewPipelineApi.ServiceTaskPipeline
        )
            return PipelineRole.Execute;

        return
            name.StartsWith("Define", StringComparison.Ordinal)
            && _phases.Contains(name["Define".Length..], StringComparer.Ordinal)
            && PipelineSyntax.SimpleName(method.ReturnType) == PreviewPipelineApi.ProcessTaskPipeline
            ? PipelineRole.Phase
            : PipelineRole.Helper;
    }

    /// <summary>The rewriter that gives the method its new shape, or <c>null</c> with a manual finding when it cannot be decided.</summary>
    public static PipelineMethodRewriter? PlanMethod(
        PipelineMethod method,
        PipelineHelperResolver helpers,
        PipelineStepTies steps,
        CSharpNames csharpNames,
        List<PlannedFinding> findings
    )
    {
        var targetLocation = method.File.At(method.Method);
        var targetSymbol = PipelineSyntax.MemberName(method.Method);
        if (method.Variants.Count != 1)
        {
            var isUnknown = method.Variants.Count == 0;
            var code = isUnknown ? "csharp.rewrite.preview.unknownVariant" : "csharp.rewrite.preview.bothVariants";
            findings.Add(shift =>
                Finding.Manual(
                    code,
                    $"{shift(targetLocation).Format()}: {targetSymbol} takes or returns a {PipelineApiNames.Builder}, and "
                        + (
                            isUnknown
                                ? "nothing shows whether it composes a service task or a lifecycle phase"
                                : "it composes both a service task and a lifecycle phase"
                        )
                        + $". Give it {PipelineApiNames.ServiceTaskBuilder} for {PipelineApiNames.DefineExecute} or "
                        + $"{PipelineApiNames.LifecycleBuilder} for DefineStart, DefineEnd and DefineAbandon, one copy for "
                        + "each when both use it, and compose a service task's with Stage and ExternalStage.",
                    [targetLocation.Evidence(targetSymbol)]
                )
            );
            return null;
        }

        var variant = method.Variants.Single();
        var phase = method.Role == PipelineRole.Phase ? method.Method.Identifier.ValueText["Define".Length..] : null;
        if (phase is not null && method.Method.Body is { Statements.Count: 0 } stubBody)
            return PortStub(method, phase, stubBody, targetLocation, targetSymbol, csharpNames, findings);

        var rewriter = new PipelineMethodRewriter(
            variant,
            returnsVoid: method.Role != PipelineRole.Helper,
            returnsChain: method.Role == PipelineRole.Execute
        );
        foreach (var node in method.Method.DescendantNodesAndSelf())
        {
            if (PipelineSyntax.DeclaredType(node) is { } type && PipelineSyntax.IsBuilder(type))
                rewriter.Retype.Add(type);
        }

        var unsupported = new List<CompositionProblem>();
        var stepArguments = new List<(ArgumentSyntax Argument, PipelineStepRole Role)>();
        if (variant == PipelineApiNames.ServiceTaskVariant)
            PlanServiceTask(method, helpers, rewriter, stepArguments, unsupported);
        else
            PlanLifecycle(method, helpers, rewriter, unsupported);

        unsupported.AddRange(Unplaced(method, helpers, rewriter));
        unsupported.AddRange(PipelineStepTies.Check(method, stepArguments));
        if (unsupported.Count > 0)
        {
            findings.Add(shift =>
            {
                var evidence = new List<Evidence> { targetLocation.Evidence(targetSymbol) };
                foreach (var problem in unsupported)
                {
                    evidence.Add(problem.Site.Evidence(problem.Symbol));
                    if (problem.Related is { } other)
                        evidence.Add(other.Evidence());
                }

                var location = $"{shift(targetLocation).Format()}: {targetSymbol}";
                var message =
                    $"{location} has {string.Join("; ", unsupported.Select(problem => problem.Describe(shift)))}, so it was left as it is. "
                    + (
                        variant == PipelineApiNames.LifecycleVariant
                            ? $"Make it take a {PipelineApiNames.LifecycleBuilder} and compose its stages with Stage, "
                                + "returning nothing, as in public void DefineEnd(PipelineBuilder.Lifecycle pipeline) "
                                + "=> pipeline.Stage(First).Stage(Second);"
                            : $"Make it take a {PipelineApiNames.ServiceTaskBuilder} and compose a stage with Stage and "
                                + "a send with its reply handler with ExternalStage, as in public void "
                                + "DefineExecute(PipelineBuilder.ServiceTask pipeline) => pipeline.ExternalStage(Send, "
                                + "OnReply, timeout: TimeSpan.FromDays(7), onTimeout: OnTimeout).Stage(Archive);"
                    );
                return Finding.Manual("csharp.rewrite.preview.blockedComposition", message, [.. evidence.Distinct()]);
            });
            return null;
        }

        steps.Add(method, rewriter, stepArguments);
        var role = method.Role;
        var renamedFinally = rewriter.Renames.Count > 0;
        var mergedExternalStages = rewriter.ExternalStages.Count > 0;
        findings.Add(shift =>
        {
            var location = $"{shift(targetLocation).Format()}: {targetSymbol}";
            var renamed = renamedFinally ? ", with Finally as Stage" : "";
            var merged = mergedExternalStages ? ", with each send and its reply handler as one ExternalStage" : "";
            var message = role switch
            {
                PipelineRole.Execute =>
                    $"{location} takes a {PipelineApiNames.ServiceTaskBuilder} and returns nothing{renamed}{merged}.",
                PipelineRole.Phase => $"{location} takes a {PipelineApiNames.LifecycleBuilder} and returns nothing.",
                _ => $"{location} takes a {PipelineApiNames.Builder}.{variant}, as the pipelines it is part of"
                    + $"{renamed}{merged}.",
            };
            return Finding.Changed("csharp.rewrite.preview.compose", message, [targetLocation.Evidence(targetSymbol)]);
        });
        return rewriter;
    }

    /// <summary>Reports a <c>PipelineBuilder</c> declared outside pipeline methods, such as a field.</summary>
    public static void ReportStrayBuilders(CSharpFile file, HashSet<SyntaxNode> reported, List<PlannedFinding> findings)
    {
        var sites = new SortedDictionary<int, PipelinePlace>();
        foreach (
            var identifier in file.Root.DescendantNodes(node => !reported.Contains(node)).OfType<IdentifierNameSyntax>()
        )
        {
            if (PipelineSyntax.BuilderReference(identifier) is { } type)
            {
                var site = file.At(type);
                sites.TryAdd(site.Line, site);
            }
        }

        foreach (var site in sites.Values)
        {
            var captured = site;
            findings.Add(shift =>
                Finding.Manual(
                    "csharp.rewrite.preview.strayBuilder",
                    $"{shift(captured).Format()}: this {PipelineApiNames.Builder} is not a parameter or local of a "
                        + "method that composes a pipeline, so it cannot be given a variant. "
                        + $"Use {PipelineApiNames.ServiceTaskBuilder} for a service task's or {PipelineApiNames.LifecycleBuilder} for "
                        + "DefineStart, DefineEnd and DefineAbandon.",
                    [captured.Evidence(PipelineApiNames.Builder)]
                )
            );
        }
    }

    /// <summary>
    /// Adjusts line numbers shown in messages after earlier methods in the same file grow or shrink. Evidence keeps
    /// its pre-rewrite line.
    /// </summary>
    /// <param name="replacements">The nodes replaced in each file.</param>
    /// <param name="addedUsings">How many using directives were added at the top of each file, by its path.</param>
    public static Func<PipelinePlace, PipelinePlace> LocationShifter(
        Dictionary<CSharpFile, Dictionary<SyntaxNode, SyntaxNode>> replacements,
        IReadOnlyDictionary<string, int> addedUsings
    )
    {
        var shifts = replacements.ToDictionary(
            static pair => pair.Key.Path.Value,
            static pair =>
                pair.Value.Select(static replacement =>
                        (
                            End: replacement.Key.GetLocation().GetLineSpan().EndLinePosition.Line + 1,
                            Grown: replacement.Value.ToFullString().Count(static c => c == '\n')
                                - replacement.Key.ToFullString().Count(static c => c == '\n')
                        )
                    )
                    .Where(static shift => shift.Grown != 0)
                    .ToList(),
            StringComparer.Ordinal
        );
        if (shifts.Values.All(static changes => changes.Count == 0) && addedUsings.Values.All(added => added == 0))
            return static site => site;

        return site =>
        {
            if (!shifts.TryGetValue(site.Path.Value, out var changes))
                return site;
            var line = site.Line + addedUsings.GetValueOrDefault(site.Path.Value);
            foreach (var (end, grown) in changes)
            {
                if (end < site.Line)
                    line += grown;
            }
            return site with { Line = line };
        };
    }

    private static void PlanServiceTask(
        PipelineMethod method,
        PipelineHelperResolver helpers,
        PipelineMethodRewriter rewriter,
        List<(ArgumentSyntax Argument, PipelineStepRole Role)> stepArguments,
        List<CompositionProblem> unsupported
    )
    {
        if (
            method.Role == PipelineRole.Helper
            && PipelineSyntax.SimpleName(method.Method.ReturnType) == PreviewPipelineApi.ServiceTaskPipeline
        )
        {
            rewriter.Replace[method.Method.ReturnType] = ServiceTaskBuilderType(method);
        }

        var sends = new List<InvocationExpressionSyntax>();
        var handlers = new List<InvocationExpressionSyntax>();
        foreach (var (name, invocation) in helpers.BuilderCalls(method))
        {
            switch (name)
            {
                case PreviewPipelineApi.Finally:
                    rewriter.Renames[invocation] = PipelineApiNames.Stage;
                    AddStep(stepArguments, PipelineSyntax.Argument(invocation, "work", 0), PipelineStepRole.Final);
                    break;
                case PipelineApiNames.Stage when PipelineSyntax.HasOutArgument(invocation):
                    sends.Add(invocation);
                    break;
                case PipelineApiNames.Stage:
                    AddStep(stepArguments, PipelineSyntax.Argument(invocation, "work", 0), PipelineStepRole.Stage);
                    break;
                case PreviewPipelineApi.HandleReplies or PreviewPipelineApi.ConcludeOnReplies:
                    handlers.Add(invocation);
                    break;
                case PreviewPipelineApi.Build:
                    var buildSite = method.File.CallSite(invocation);
                    unsupported.Add(
                        new(buildSite, PreviewPipelineApi.Build, shift => $"Build() at line {shift(buildSite).Line}")
                    );
                    break;
            }
        }

        PipelineExternalStages.Plan(method, sends, handlers, rewriter, stepArguments, unsupported);
        if (method.Role == PipelineRole.Execute)
            PlanReturns(method, helpers, rewriter, [], unsupported);
    }

    private static void AddStep(
        List<(ArgumentSyntax Argument, PipelineStepRole Role)> stepArguments,
        ArgumentSyntax? argument,
        PipelineStepRole role
    )
    {
        if (argument is not null)
            stepArguments.Add((argument, role));
    }

    private static void PlanLifecycle(
        PipelineMethod method,
        PipelineHelperResolver helpers,
        PipelineMethodRewriter rewriter,
        List<CompositionProblem> unsupported
    )
    {
        var builds = new List<InvocationExpressionSyntax>();
        foreach (var (name, invocation) in helpers.BuilderCalls(method))
        {
            if (name == PreviewPipelineApi.Build)
            {
                builds.Add(invocation);
            }
            else if (name != PipelineApiNames.Stage || PipelineSyntax.HasOutArgument(invocation))
            {
                var site = method.File.CallSite(invocation);
                var callName = name;
                unsupported.Add(new(site, callName, shift => $"{callName} at line {shift(site).Line}"));
            }
        }

        if (
            method.Role == PipelineRole.Helper
            && (
                builds.Count > 0
                || PipelineSyntax.SimpleName(method.Method.ReturnType) == PreviewPipelineApi.ProcessTaskPipeline
            )
        )
        {
            unsupported.Add(
                new(method.File.At(method.Method), PreviewPipelineApi.Build, _ => "Build(), which its callers return")
            );
        }
        else if (method.Role == PipelineRole.Phase)
        {
            PlanReturns(method, helpers, rewriter, builds, unsupported);
        }
    }

    private static TypeSyntax ServiceTaskBuilderType(PipelineMethod method)
    {
        var builder = method
            .Method.ParameterList.Parameters.Select(static parameter => parameter.Type)
            .OfType<NameSyntax>()
            .FirstOrDefault(PipelineSyntax.IsBuilder);
        return SyntaxFactory.QualifiedName(
            builder?.WithoutTrivia() ?? SyntaxFactory.IdentifierName(PipelineApiNames.Builder),
            SyntaxFactory.IdentifierName(PipelineApiNames.ServiceTaskVariant)
        );
    }

    private static IEnumerable<CompositionProblem> Unplaced(
        PipelineMethod method,
        PipelineHelperResolver helpers,
        PipelineMethodRewriter rewriter
    )
    {
        var builderCalls = helpers.BuilderCalls(method).Select(static call => call.Invocation).ToHashSet();
        foreach (var invocation in method.Method.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var (receiver, name) = invocation.Expression switch
            {
                MemberAccessExpressionSyntax access => (access.Expression, access.Name.Identifier.ValueText),
                MemberBindingExpressionSyntax binding => (
                    invocation.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>()?.Expression,
                    binding.Name.Identifier.ValueText
                ),
                _ => (null, null),
            };
            if (
                receiver is not null
                && name is not null
                && PreviewPipelineApi.RemovedBuilderMethods.ContainsKey(name)
                && !builderCalls.Contains(invocation)
                && !IsNotBuilder(receiver, method, helpers)
            )
            {
                var site = method.File.CallSite(invocation);
                yield return new CompositionProblem(
                    site,
                    name,
                    shift => $"{name} at line {shift(site).Line} on something it cannot tell apart from the builder"
                );
            }
        }

        foreach (var access in method.Method.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            var name = access.Name.Identifier.ValueText;
            if (
                PreviewPipelineApi.RemovedBuilderMethods.ContainsKey(name)
                && !(access.Parent is InvocationExpressionSyntax call && call.Expression == access)
                && !IsNotBuilder(access.Expression, method, helpers)
            )
            {
                var site = method.File.At(access);
                yield return new CompositionProblem(
                    site,
                    name,
                    shift => $"{name} at line {shift(site).Line} as a method group"
                );
            }
        }

        foreach (var type in PipelineSyntax.BuilderReferences(method.Method).Where(t => !rewriter.Retype.Contains(t)))
        {
            var site = method.File.At(type);
            yield return new CompositionProblem(
                site,
                PipelineApiNames.Builder,
                shift => $"a {PipelineApiNames.Builder} it cannot give a variant at line {shift(site).Line}"
            );
        }

        foreach (
            var pipeline in method
                .Method.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(name =>
                    name.Identifier.ValueText
                        is PreviewPipelineApi.ServiceTaskPipeline
                            or PreviewPipelineApi.ProcessTaskPipeline
                    && PipelineSyntax.IsTypeReference(name)
                    && !IsReturnTypeLost(name, method, rewriter)
                )
        )
        {
            var site = method.File.At(pipeline);
            var typeName = pipeline.Identifier.ValueText;
            yield return new CompositionProblem(site, typeName, shift => $"a {typeName} at line {shift(site).Line}");
        }

        foreach (
            var disabled in method
                .Method.DescendantTrivia()
                .Where(trivia =>
                    trivia.IsKind(SyntaxKind.DisabledTextTrivia)
                    && trivia.SpanStart >= method.Method.SpanStart
                    && PreviewPipelineApi.AnyName.IsMatch(trivia.ToString())
                )
        )
        {
            var site = method.File.AtPosition(disabled.SpanStart);
            yield return new CompositionProblem(
                site,
                "",
                shift =>
                    $"code disabled by a preprocessor directive at line {shift(site).Line} that names the previews' pipeline API"
            );
        }
    }

    private static bool IsReturnTypeLost(
        IdentifierNameSyntax name,
        PipelineMethod method,
        PipelineMethodRewriter rewriter
    )
    {
        var returnType = method.Method.ReturnType;
        var isReturnType =
            returnType.Span.Contains(name.Span) && PipelineSyntax.SimpleName(returnType) == name.Identifier.ValueText;
        return isReturnType && (method.Role != PipelineRole.Helper || rewriter.Replace.ContainsKey(returnType));
    }

    private static bool IsNotBuilder(
        ExpressionSyntax expression,
        PipelineMethod method,
        PipelineHelperResolver helpers
    ) =>
        !expression
            .DescendantNodesAndSelf()
            .Any(node =>
                node switch
                {
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText is var name
                        && (
                            name == PipelineApiNames.Builder
                            || method.Builders.Contains(name)
                            || helpers.BuilderMembers.Contains(name)
                        ),
                    InvocationExpressionSyntax invocation => helpers.Resolve(invocation, method).Count > 0,
                    _ => false,
                }
            );

    private static void PlanReturns(
        PipelineMethod method,
        PipelineHelperResolver helpers,
        PipelineMethodRewriter rewriter,
        List<InvocationExpressionSyntax> builds,
        List<CompositionProblem> unsupported
    )
    {
        var handled = new HashSet<InvocationExpressionSyntax>();
        if (method.Method.ExpressionBody is { Expression: var arrow })
        {
            if (ReturnedChain(arrow, method, helpers, rewriter) is not { } chain)
            {
                unsupported.Add(
                    new(method.File.At(arrow), "", _ => "an expression body that is not a composed pipeline")
                );
                return;
            }

            if (arrow is InvocationExpressionSyntax build)
                handled.Add(build);

            rewriter.EmptyBody =
                PipelineSyntax.Unwrap(chain) is not InvocationExpressionSyntax and not ThrowExpressionSyntax;
            if (
                rewriter.EmptyBody
                && method
                    .Method.ExpressionBody.DescendantTrivia()
                    .Concat(method.Method.SemicolonToken.LeadingTrivia)
                    .Any(PipelineSyntax.IsDirectiveOrDisabled)
            )
            {
                unsupported.Add(
                    new(
                        method.File.At(arrow),
                        "",
                        _ => "preprocessor directives in an expression body that is only Build()"
                    )
                );
                return;
            }
        }

        var returns = method
            .Method.DescendantNodes()
            .OfType<ReturnStatementSyntax>()
            .Where(statement => PipelineSyntax.OwningFunction(statement) == method.Method);
        foreach (var statement in returns)
        {
            if (
                statement.Expression is not { } returned
                || ReturnedChain(returned, method, helpers, rewriter) is not { } chain
            )
            {
                var site = method.File.At(statement);
                unsupported.Add(
                    new(site, "", shift => $"a return at line {shift(site).Line} that is not a composed pipeline")
                );
                continue;
            }

            if (returned is InvocationExpressionSyntax build)
                handled.Add(build);

            var composes =
                PipelineSyntax.Unwrap(chain) is InvocationExpressionSyntax invocation
                && !rewriter.Strips.Contains(invocation);
            var isLast =
                statement.Parent is BlockSyntax block
                && block == method.Method.Body
                && block
                    .Statements.SkipWhile(other => other != statement)
                    .Skip(1)
                    .All(static other => other is LocalFunctionStatementSyntax);
            PipelineReturnChange? change = (isLast, composes, statement.Parent) switch
            {
                (true, false, _) => PipelineReturnChange.Remove,
                (true, true, _) => PipelineReturnChange.Statement,
                (false, false, _) => PipelineReturnChange.ReturnVoid,
                (false, true, BlockSyntax) => PipelineReturnChange.Expand,
                _ => null,
            };
            if (change is not { } planned)
            {
                var site = method.File.At(statement);
                unsupported.Add(new(site, "", shift => $"an early return at line {shift(site).Line} outside a block"));
                continue;
            }

            // Without the chain, a directive inside the return has nothing left to hold in every configuration.
            if (
                planned is PipelineReturnChange.Remove or PipelineReturnChange.ReturnVoid
                && PipelineSyntax.HasInnerDirectives(statement)
            )
            {
                var site = method.File.At(statement);
                unsupported.Add(
                    new(site, "", shift => $"preprocessor directives in the return at line {shift(site).Line}")
                );
                continue;
            }

            rewriter.Returns[statement] = planned;
        }

        foreach (var build in builds.Where(build => !handled.Contains(build)))
        {
            var site = method.File.CallSite(build);
            unsupported.Add(new(site, PreviewPipelineApi.Build, shift => $"Build() at line {shift(site).Line}"));
        }
    }

    private static ExpressionSyntax? ReturnedChain(
        ExpressionSyntax expression,
        PipelineMethod method,
        PipelineHelperResolver helpers,
        PipelineMethodRewriter rewriter
    )
    {
        if (!rewriter.ReturnsChain)
        {
            return
                expression
                    is InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax
                        {
                            Name.Identifier.ValueText: PreviewPipelineApi.Build,
                            Expression: var chain,
                        },
                        ArgumentList.Arguments.Count: 0,
                    }
                && helpers.IsBuilderExpression(chain, method)
                ? chain
                : null;
        }

        return PipelineSyntax.Unwrap(expression) switch
        {
            ThrowExpressionSyntax thrown => thrown,
            // On something other than the builder, Unplaced reports it.
            InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: PreviewPipelineApi.Finally or PreviewPipelineApi.ConcludeOnReplies
                },
            } => expression,
            InvocationExpressionSyntax invocation
                when helpers.Resolve(invocation, method) is { Count: > 0 } targets
                    && targets.All(static target =>
                        PipelineSyntax.SimpleName(target.Method.ReturnType) == PreviewPipelineApi.ServiceTaskPipeline
                        || PipelineSyntax.IsBuilder(target.Method.ReturnType)
                    ) => expression,
            _ => null,
        };
    }

    private static PipelineMethodRewriter? PortStub(
        PipelineMethod method,
        string phase,
        BlockSyntax body,
        PipelinePlace targetLocation,
        string targetSymbol,
        CSharpNames csharpNames,
        List<PlannedFinding> findings
    )
    {
        if (StubCallName().Match(body.ToFullString()) is not { Success: true } match)
        {
            findings.Add(shift =>
                Finding.Manual(
                    "csharp.rewrite.preview.emptyPhase",
                    $"{shift(targetLocation).Format()}: {targetSymbol} has no statements, so it returns no pipeline. Make it public void "
                        + $"Define{phase}({PipelineApiNames.LifecycleBuilder} pipeline) and compose its stages on pipeline.",
                    [targetLocation.Evidence(targetSymbol)]
                )
            );
            return null;
        }

        var callName = match.Groups["call"].Value;
        findings.Add(shift =>
            Finding.Changed(
                "csharp.rewrite.preview.updateStub",
                $"{shift(targetLocation).Format()}: {targetSymbol} was a port stub from an earlier upgrade. It takes a {PipelineApiNames.LifecycleBuilder} now, "
                    + $"and still stops the build until {callName} is ported to stages.",
                [targetLocation.Evidence(targetSymbol)]
            )
        );
        var (stub, imports) = ProcessTaskLifecycle.Stub(
            method.Method,
            phase,
            callName,
            method.File.Semantics,
            csharpNames
        );
        return new PipelineMethodRewriter(PipelineApiNames.LifecycleVariant, returnsVoid: true, returnsChain: false)
        {
            Replacement = stub.WithTriviaFrom(method.Method),
            Imports = imports,
        };
    }

    /// <summary>
    /// The v8 method an earlier preview's port stub names, from its <c>#error</c> line or, once that is removed, its
    /// comment.
    /// </summary>
    [GeneratedRegex(
        @"(?:#error Port (?<call>\w+) to stages in Define|v9 no longer calls (?<call>\w+)\(string taskId)",
        RegexOptions.CultureInvariant
    )]
    private static partial Regex StubCallName();
}
