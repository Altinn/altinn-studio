using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Auto-migration for the <c>IProcessTask</c> lifecycle members v9 removes. In v8 a process task implemented
/// <c>Start</c>, <c>End</c> and <c>Abandon</c>, each <c>(string taskId, Instance instance)</c>, and the libraries
/// called them as the process moved. v9 has no such members: a task composes the work for each phase as stages with
/// <c>DefineStart</c>, <c>DefineEnd</c> and <c>DefineAbandon</c>, and the defaults compose nothing, so a v8
/// implementation would compile and then silently do nothing when the task starts, ends or is abandoned.
/// </summary>
/// <remarks>
/// <p>A v8 method that does nothing, such as one that returns <c>Task.CompletedTask</c>, is removed: the v9 default
/// composes no stages and plans no step. One the app may still call or override is kept and reported.</p>
/// <p>A v8 method that does work is not wrapped as one stage. That would compile and keep it running, but as one
/// stage that writes behind the stage's data mutator and repeats every call on a retry, while looking finished. It
/// gets a <c>Define</c> member beside it instead that stops the build with <c>#error</c>, and a comment that says how
/// to port the work: one stage per call to another service, instance data through the data mutator, and each stage
/// safe to retry. The member throws until the work is ported, so the app refuses to start if only the
/// <c>#error</c> is removed. The v8 method stays as the code to port from. An explicit implementation becomes a private
/// method, since v9 has no interface member for it to implement, under another name when the type also has an
/// implicit method of that signature. A type that already composes the phase keeps what it has; its v8 method stays
/// as the type's own method.</p>
/// <p>With a semantic model the implementations are resolved exactly, through
/// <see cref="INamedTypeSymbol.FindImplementationForInterfaceMember"/>, so a method inherited from a base class
/// gets the definition beside it, which the derived task then inherits, and an overload that only looks alike is
/// never mistaken for the implementation. Without one, a type is an implementation when its own base list names the
/// interface, or another declaration of the same partial type does, and the method is found by name and parameter
/// types in the type's own declaration. A same-named interface declared in the app makes that ambiguous, and a base
/// class may hold the methods, so both are reported instead of rewritten.</p>
/// </remarks>
internal sealed class ProcessTaskLifecycleMigration
{
    private const string InterfaceNamespace = "Altinn.App.Core.Internal.Process.ProcessTasks";
    private const string InterfaceName = "IProcessTask";
    private const string BuilderTypeName = PipelineApi.Namespace + "." + PipelineApi.Builder;
    private const string NotImplementedTypeName = "System.NotImplementedException";

    private static readonly string[] _phases = ["Start", "End", "Abandon"];
    private static readonly string[] _legacyParameterTypes = ["string", "Instance"];

    /// <summary>
    /// What becomes of a v8 method.
    /// </summary>
    private enum Change
    {
        /// <summary>
        /// It does nothing: removed.
        /// </summary>
        Remove,

        /// <summary>
        /// It does work: a <c>Define</c> stub that stops the build is added beside it.
        /// </summary>
        AddDefinition,

        /// <summary>
        /// The type composes the phase already: only made private, when it is an explicit implementation.
        /// </summary>
        KeepAsOwnMethod,
    }

    /// <summary>
    /// Whether the type already has a member that can be the phase's v9 definition.
    /// </summary>
    private enum ExistingDefinition
    {
        None,
        Implemented,

        /// <summary>
        /// A <c>Define</c> member of that signature that v9 cannot call, such as a private helper.
        /// </summary>
        Blocked,
    }

    /// <param name="CallName">The name the v8 method keeps: its own, or the private name it gets.</param>
    private sealed record Rewrite(
        ScannedCSharpFile File,
        MethodDeclarationSyntax Method,
        string Phase,
        string CallName,
        Change Change,
        bool ToPrivate
    );

    private readonly CSharpSourceScanner _scanner;

    public ProcessTaskLifecycleMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var findings = new List<UpgradeFinding>();
        // Snapshot: Update replaces list entries, which would invalidate a live enumerator.
        var files = _scanner.Files.ToArray();
        var filesByTree = files.ToDictionary(static file => file.Root.SyntaxTree, static file => file);
        var declarations = files
            .SelectMany(
                file => file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>(),
                (file, type) => (file, type)
            )
            .ToList();
        var appDeclaresInterface = files
            .SelectMany(static file => file.Root.DescendantNodes().OfType<InterfaceDeclarationSyntax>())
            .Any(static declaration => declaration.Identifier.ValueText == InterfaceName);
        // Names the app calls with two arguments, as a v8 lifecycle method would be: a method that does nothing is
        // kept when the app may call it.
        var calledNames = files
            .SelectMany(static file => file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Where(static invocation => invocation.ArgumentList.Arguments.Count == _legacyParameterTypes.Length)
            .Select(static invocation => CalledName(invocation.Expression))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        // A partial type lists the interface in one declaration and may hold the methods in another.
        var partialImplementers = declarations
            .Where(static pair => pair.type.Modifiers.Any(SyntaxKind.PartialKeyword) && ListsInterface(pair.type))
            .Select(static pair => pair.type.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);

        var rewrites = new List<Rewrite>();
        var handled = new HashSet<MethodDeclarationSyntax>();
        foreach (var (file, type) in declarations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.SemanticModel is { } semanticModel)
            {
                if (
                    semanticModel.GetDeclaredSymbol(type, cancellationToken) is { } symbol
                    && symbol.AllInterfaces.FirstOrDefault(IsSdkProcessTask) is { } contract
                )
                {
                    rewrites.AddRange(
                        FindSemanticRewrites(file, type, symbol, contract, filesByTree, calledNames, handled, findings)
                    );
                }

                continue;
            }

            var implements =
                ListsInterface(type)
                || (
                    type.Modifiers.Any(SyntaxKind.PartialKeyword)
                    && partialImplementers.Contains(type.Identifier.ValueText)
                );
            if (!implements)
            {
                continue;
            }

            if (appDeclaresInterface)
            {
                var site = file.At(type);
                findings.Add(
                    UpgradeFinding.Manual(
                        "csharp.rewrite.lifecycle.ambiguous",
                        $"{site.Format()}: {type.Identifier.Text} may implement the v9 {InterfaceName} or the "
                            + "app's own interface of that name, which cannot be told apart without a compilation of the "
                            + "app. If it implements the Altinn one, compose its Start, End and Abandon work with "
                            + "DefineStart, DefineEnd and DefineAbandon by hand.",
                        [site.Evidence(type.Identifier.Text)]
                    )
                );
                continue;
            }

            var unresolvedInheritance =
                MayInheritMethods(type) && !ReportInheritedPorts(type, declarations, handled, findings);
            rewrites.AddRange(
                FindSyntacticRewrites(
                    file,
                    type,
                    calledNames,
                    handled,
                    findings,
                    unresolvedInheritance: unresolvedInheritance
                )
            );
        }

        foreach (var fileRewrites in rewrites.GroupBy(static rewrite => rewrite.File))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = fileRewrites.Key;
            var byMethod = fileRewrites.ToDictionary(static rewrite => rewrite.Method);
            var root = file.Root.TrackNodes(byMethod.Keys);
            foreach (var (original, rewrite) in byMethod)
            {
                var current =
                    root.GetCurrentNode(original) ?? throw new InvalidOperationException("Tracked node lost.");
                if (rewrite.Change == Change.Remove)
                {
                    root =
                        root.RemoveNode(current, SyntaxRemoveOptions.KeepDirectives)
                        ?? throw new InvalidOperationException("Removing a member removed the file.");
                    continue;
                }

                var method = rewrite.ToPrivate ? MakePrivate(current, rewrite.CallName) : current;
                var replacements =
                    rewrite.Change == Change.AddDefinition
                        ? new MemberDeclarationSyntax[] { method, Definition(rewrite.Phase, rewrite.CallName, current) }
                        : [method];
                root = root.ReplaceNode(current, replacements);
            }

            _scanner.Update(file, root);
        }

        return new MigrationResult(findings: findings);
    }

    /// <summary>
    /// The implementations of the v8 members for one type, resolved through the compilation: the method a phase binds
    /// to, wherever it is declared, with the definition added beside it. A phase whose v8 member the contract no
    /// longer has (the app compiled against v9) falls back to the type's own declaration, by syntax.
    /// </summary>
    private static IEnumerable<Rewrite> FindSemanticRewrites(
        ScannedCSharpFile file,
        TypeDeclarationSyntax type,
        INamedTypeSymbol symbol,
        INamedTypeSymbol contract,
        IReadOnlyDictionary<SyntaxTree, ScannedCSharpFile> filesByTree,
        IReadOnlySet<string> calledNames,
        HashSet<MethodDeclarationSyntax> handled,
        List<UpgradeFinding> findings
    )
    {
        foreach (var phase in _phases)
        {
            var member = contract
                .GetMembers(phase)
                .OfType<IMethodSymbol>()
                .FirstOrDefault(static member => member.Parameters.Length == _legacyParameterTypes.Length);
            if (member is null)
            {
                foreach (var fallback in FindSyntacticRewrites(file, type, calledNames, handled, findings, phase))
                {
                    yield return fallback;
                }

                continue;
            }

            if (
                symbol.FindImplementationForInterfaceMember(member) is not IMethodSymbol implementation
                || implementation.ContainingType.TypeKind == TypeKind.Interface
            )
            {
                continue;
            }

            if (Locate(implementation, filesByTree) is not { } found)
            {
                var site = file.At(type);
                findings.Add(
                    UpgradeFinding.Manual(
                        "csharp.rewrite.lifecycle.external",
                        $"{site.Format()}: {symbol.Name} implements {InterfaceName}.{phase} through "
                            + $"{implementation.ContainingType.Name}.{phase}, which is outside the app's source. v9 has no "
                            + $"such member: give {symbol.Name} a Define{phase} that runs that work as stages.",
                        [site.Evidence(symbol.Name)]
                    )
                );
                continue;
            }

            var (declaringFile, method) = found;
            if (!handled.Add(method))
            {
                continue;
            }

            var definitions = BaseTypes(symbol)
                .SelectMany(baseType => baseType.GetMembers("Define" + phase).OfType<IMethodSymbol>())
                .Where(static definition =>
                    definition.Parameters.Length == 1 && IsLifecycleBuilder(definition.Parameters[0].Type)
                )
                .ToList();
            var existing = Existing(definitions.Count, definitions.Any(IsImplementation));
            var isExplicit = implementation.ExplicitInterfaceImplementations.Length > 0;
            var mayBeCalled = implementation.IsVirtual || implementation.IsOverride || calledNames.Contains(phase);
            var collides =
                isExplicit
                && implementation
                    .ContainingType.GetMembers(phase)
                    .OfType<IMethodSymbol>()
                    .Any(other => SameParameterTypes(other, implementation));
            var reservedNames = implementation
                .ContainingType.GetMembers()
                .Select(static other => other.Name)
                .ToHashSet(StringComparer.Ordinal);
            var inheritedBy = SymbolEqualityComparer.Default.Equals(implementation.ContainingType, symbol)
                ? null
                : symbol.Name;

            if (
                Decide(
                    declaringFile,
                    method,
                    phase,
                    existing,
                    isExplicit,
                    collides,
                    mayBeCalled,
                    reservedNames,
                    inheritedBy,
                    findings
                ) is
                { } rewrite
            )
            {
                yield return rewrite;
            }
        }
    }

    /// <summary>
    /// The syntax fallback: the method by name and parameter types in the type's own declaration, an explicit
    /// implementation preferred over an implicit one of the same shape, which v8 then never called.
    /// </summary>
    private static IEnumerable<Rewrite> FindSyntacticRewrites(
        ScannedCSharpFile file,
        TypeDeclarationSyntax type,
        IReadOnlySet<string> calledNames,
        HashSet<MethodDeclarationSyntax> handled,
        List<UpgradeFinding> findings,
        string? onlyPhase = null,
        bool unresolvedInheritance = false
    )
    {
        var methods = type.Members.OfType<MethodDeclarationSyntax>().ToList();
        var reservedNames = type.Members.Select(MemberName).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var found = false;
        foreach (var phase in onlyPhase is null ? _phases : [onlyPhase])
        {
            var candidates = methods
                .Where(method =>
                    method.Identifier.ValueText == phase
                    && HasParameterTypes(method, _legacyParameterTypes)
                    && (
                        method.ExplicitInterfaceSpecifier is null
                        || SimpleName(method.ExplicitInterfaceSpecifier.Name) == InterfaceName
                    )
                )
                .ToList();
            var method =
                candidates.FirstOrDefault(static candidate => candidate.ExplicitInterfaceSpecifier is not null)
                ?? candidates.FirstOrDefault();
            if (method is null || !handled.Add(method))
            {
                continue;
            }

            found = true;
            var isExplicit = method.ExplicitInterfaceSpecifier is not null;
            var definitions = methods.Where(other => IsPhaseDefinition(other, phase)).ToList();
            var mayBeCalled =
                method.Modifiers.Any(SyntaxKind.VirtualKeyword)
                || method.Modifiers.Any(SyntaxKind.OverrideKeyword)
                || calledNames.Contains(phase);
            if (
                Decide(
                    file,
                    method,
                    phase,
                    Existing(definitions.Count, definitions.Any(IsImplementation)),
                    isExplicit,
                    candidates.Count > 1,
                    mayBeCalled,
                    reservedNames,
                    inheritedBy: null,
                    findings
                ) is
                { } rewrite
            )
            {
                yield return rewrite;
            }
        }

        if (!found && unresolvedInheritance)
        {
            var site = file.At(type);
            findings.Add(
                UpgradeFinding.Manual(
                    "csharp.rewrite.lifecycle.mayInherit",
                    $"{site.Format()}: {type.Identifier.Text} lists {InterfaceName} but declares none of Start, End "
                        + "and Abandon, so a base class may hold them, which cannot be followed without a compilation of "
                        + "the app. If it does, give the task a DefineStart, DefineEnd or DefineAbandon that runs that work "
                        + "as stages.",
                    [site.Evidence(type.Identifier.Text)]
                )
            );
        }
    }

    /// <summary>
    /// What becomes of one v8 method and the decision that led to the edit.
    /// </summary>
    private static Rewrite? Decide(
        ScannedCSharpFile file,
        MethodDeclarationSyntax method,
        string phase,
        ExistingDefinition existing,
        bool isExplicit,
        bool collides,
        bool mayBeCalled,
        IReadOnlySet<string> reservedNames,
        string? inheritedBy,
        List<UpgradeFinding> findings
    )
    {
        var site = file.At(method);
        var member = MemberName(method);
        var location = $"{site.Format()}: {member}";
        var definitionName = "Define" + phase;
        // A generated definition deliberately fails. In particular, the implicit method beside a former
        // explicit implementation is the wrong method to migrate or remove on a second run.
        if (
            existing == ExistingDefinition.Implemented
            && method.Parent is TypeDeclarationSyntax type
            && PendingPort(file, type, phase, inheritedBy) is { } pending
        )
        {
            findings.Add(pending.Finding);
            return null;
        }

        if (DoesNothing(method))
        {
            // An explicit implementation cannot be called by name, and v9 has no member for it to implement.
            if (isExplicit || !mayBeCalled)
            {
                findings.Add(
                    UpgradeFinding.Changed(
                        "csharp.rewrite.lifecycle.removeEmpty",
                        $"{location}(string taskId, Instance instance) did nothing and is no longer part of "
                            + $"{InterfaceName}, so it was removed.",
                        [site.Evidence(member)]
                    )
                );
                return new Rewrite(file, method, phase, phase, Change.Remove, ToPrivate: false);
            }

            findings.Add(
                UpgradeFinding.Warning(
                    "csharp.rewrite.lifecycle.keepEmpty",
                    $"{location}(string taskId, Instance instance) is no longer part of {InterfaceName}, and v9 does not "
                        + "call it. It does nothing, so no work is lost. It was kept because the app may call or override "
                        + "it. Remove it when nothing does.",
                    [site.Evidence(member)]
                )
            );
            return null;
        }

        if (existing == ExistingDefinition.Blocked)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "csharp.rewrite.lifecycle.blocked",
                    $"{location}(string taskId, Instance instance) is no longer part of "
                        + $"{InterfaceName}, and the type's Define{phase}({PipelineApi.LifecycleBuilder}) cannot take its place: v9 "
                        + "calls only a public void instance method of that signature, or an explicit implementation. Make it one, and "
                        + $"run the {phase} work from it.",
                    [site.Evidence(member)]
                )
            );
            return null;
        }

        var callName = phase;
        if (collides)
        {
            callName = "Run" + phase;
            if (reservedNames.Contains(callName))
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "csharp.rewrite.lifecycle.nameConflict",
                        $"{location}(string taskId, Instance instance) is an explicit implementation of a member v9 "
                            + $"{InterfaceName} does not have, beside a method of the same signature, and the name "
                            + $"{callName} is taken too. Fold the two together by hand and compose the work with "
                            + $"{definitionName}.",
                        [site.Evidence(member)]
                    )
                );
                return null;
            }
        }

        if (existing == ExistingDefinition.Implemented)
        {
            var privateName = isExplicit ? callName : null;
            findings.Add(
                UpgradeFinding.Warning(
                    "csharp.rewrite.lifecycle.keepMethod",
                    $"{location}(string taskId, Instance instance) is no longer part of {InterfaceName}, and the app "
                        + $"libraries do not call it: the task composes {definitionName}, which runs instead."
                        + (privateName is not null ? $" It stays as the type's own private {privateName}." : ""),
                    [site.Evidence(member)]
                )
            );
            return isExplicit
                ? new Rewrite(file, method, phase, callName, Change.KeepAsOwnMethod, ToPrivate: true)
                : null;
        }

        findings.Add(PortToStages(site, member, phase, isExplicit ? callName : null, inheritedBy, pendingPort: false));
        return new Rewrite(file, method, phase, callName, Change.AddDefinition, ToPrivate: isExplicit);
    }

    private static UpgradeFinding PortToStages(
        CSharpLocation site,
        string member,
        string phase,
        string? privateName,
        string? inheritedBy,
        bool pendingPort
    )
    {
        var definitionName = "Define" + phase;
        return UpgradeFinding.Manual(
            "csharp.rewrite.lifecycle.portToStages",
            $"{site.Format()}: {member}(string taskId, Instance instance) is no longer part of {InterfaceName}, and v9 does not call "
                + "it."
                + (inheritedBy is { } derived ? $" {derived} implements {InterfaceName} through it." : "")
                + (
                    pendingPort
                        ? $" {definitionName} still throws. Port the work to stages and remove the generated stub. "
                        : $" Added a {definitionName} that stops the build until the work is ported to stages. "
                )
                + "Its comment says how: one stage per call to another service, instance data read and changed "
                + "through context.InstanceDataMutator, and every stage safe to retry."
                + (privateName is { } name ? $" The v8 code stays as the type's own private {name} to port from." : ""),
            [site.Evidence(member)]
        );
    }

    private static ExistingDefinition Existing(int candidates, bool anyImplementation)
    {
        if (anyImplementation)
        {
            return ExistingDefinition.Implemented;
        }

        return candidates > 0 ? ExistingDefinition.Blocked : ExistingDefinition.None;
    }

    /// <summary>
    /// A semantic upgrade can leave the port stub beside an inherited method, then its #error prevents another
    /// compilation. Report a stub on a unique direct base, without attempting any edits through inheritance.
    /// </summary>
    private static bool ReportInheritedPorts(
        TypeDeclarationSyntax task,
        IReadOnlyList<(ScannedCSharpFile File, TypeDeclarationSyntax Type)> declarations,
        HashSet<MethodDeclarationSyntax> handled,
        List<UpgradeFinding> findings
    )
    {
        var baseName = SimpleName(task.BaseList?.Types.FirstOrDefault()?.Type);
        var bases = declarations.Where(pair => pair.Type.Identifier.ValueText == baseName).Take(2).ToList();
        if (bases is not [var parent] || ListsInterface(parent.Type))
        {
            return false;
        }

        var found = false;
        foreach (var phase in _phases)
        {
            if (PendingPort(parent.File, parent.Type, phase, task.Identifier.ValueText) is { } pending)
            {
                found = true;
                if (handled.Add(pending.Source))
                {
                    findings.Add(pending.Finding);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The method that the generated definition still asks the developer to port. The finalizer can shorten both
    /// types and the developer can remove the #error before the work is done. Match the generator's exception
    /// literal exactly so an application-defined throw alone cannot make a definition into a port stub.
    /// </summary>
    private static (MethodDeclarationSyntax Source, UpgradeFinding Finding)? PendingPort(
        ScannedCSharpFile file,
        TypeDeclarationSyntax type,
        string phase,
        string? inheritedBy
    )
    {
        var methods = type.Members.OfType<MethodDeclarationSyntax>();
        var definition = methods.FirstOrDefault(method => IsPhaseDefinition(method, phase) && IsImplementation(method));
        if (
            definition?.Body?.Statements
                is not [.., ThrowStatementSyntax { Expression: ObjectCreationExpressionSyntax creation }]
            || SimpleName(creation.Type) != nameof(NotImplementedException)
            || creation.ArgumentList?.Arguments is not [{ Expression: LiteralExpressionSyntax literal }]
        )
        {
            return null;
        }

        var source = methods.FirstOrDefault(candidate =>
            (candidate.Identifier.ValueText == phase || candidate.Identifier.ValueText == "Run" + phase)
            && HasParameterTypes(candidate, _legacyParameterTypes)
            && PortInstruction(phase, candidate.Identifier.ValueText) == literal.Token.ValueText
        );
        if (source is null)
        {
            return null;
        }

        var privateName = source.Modifiers.Any(SyntaxKind.PrivateKeyword) ? source.Identifier.ValueText : null;
        var finding = PortToStages(
            file.At(source),
            $"{type.Identifier.Text}.{phase}",
            phase,
            privateName,
            inheritedBy,
            pendingPort: true
        );
        return (source, finding);
    }

    private static string PortInstruction(string phase, string callName) =>
        $"Port {callName} to stages in Define{phase}, then delete the line that throws this exception.";

    private static bool IsPhaseDefinition(MethodDeclarationSyntax method, string phase) =>
        method.Identifier.ValueText == "Define" + phase
        && method.ParameterList.Parameters is [{ Type: var builder }]
        && IsLifecycleBuilder(builder);

    /// <summary>
    /// Whether the method has no effect: it returns <c>Task.CompletedTask</c>, awaits it, or is an empty async
    /// method. Comments in the body do not count as work.
    /// </summary>
    private static bool DoesNothing(MethodDeclarationSyntax method)
    {
        if (method.ExpressionBody is { } arrow)
        {
            return IsCompletedTask(arrow.Expression);
        }

        var isAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);
        return method.Body?.Statements switch
        {
            [] => isAsync,
            [ReturnStatementSyntax { Expression: { } returned }] => !isAsync && IsCompletedTask(returned),
            [ExpressionStatementSyntax { Expression: AwaitExpressionSyntax awaited }] => isAsync
                && IsCompletedTask(awaited.Expression),
            _ => false,
        };
    }

    private static bool IsCompletedTask(ExpressionSyntax expression) =>
        expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CompletedTask" } access
        && CalledName(access.Expression) == "Task";

    /// <summary>
    /// The simple name an invocation calls, or a member access ends with.
    /// </summary>
    private static string? CalledName(ExpressionSyntax expression) =>
        expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
            _ => null,
        };

    /// <summary>
    /// The <c>Define</c> member for a v8 method that does work, laid out below it with its indentation. It stops the
    /// build with <c>#error</c>, and its last statement throws, so deleting that line alone does not let the work go
    /// silently undone: app startup composes every task's lifecycle pipelines and refuses to start when one throws,
    /// naming the task and the phase. Its comment says how to port the work, for the developer or an assistant doing
    /// the port. The type references are emitted qualified for the final pass against the upgraded project to
    /// simplify. <see cref="PreviewPipelineMigration"/> writes it too, in place of an earlier preview's stub.
    /// </summary>
    internal static MemberDeclarationSyntax Definition(string phase, string callName, MethodDeclarationSyntax method)
    {
        var indent = Indentation(method);
        var when = phase switch
        {
            "Start" => "when the task starts",
            "End" => "when the task ends",
            _ => "when the task is abandoned",
        };
        var text = $$"""

            {{indent}}public void Define{{phase}}(global::{{BuilderTypeName}}.{{PipelineApi.LifecycleVariant}} pipeline)
            {{indent}}{
            {{indent}}    #error Port {{callName}} to stages in Define{{phase}} as the comment below says, then remove this line.
            {{indent}}    // v9 no longer calls {{callName}}(string taskId, Instance instance). It runs the stages this method
            {{indent}}    // composes {{when}}, inside the process transition and before it commits, and saves and
            {{indent}}    // retries each stage on its own. Port the work in {{callName}} to stages here, then delete {{callName}}.
            {{indent}}    // - Give each call to another service its own stage, so that a retry repeats only the stage that failed.
            {{indent}}    // - Read and change instance data through context.InstanceDataMutator, not through IDataClient or
            {{indent}}    //   IInstanceClient. The mutator's changes are saved when the stage completes, and later stages see them.
            {{indent}}    // - Make each stage safe to run more than once. context.StepId is the same on every retry of a stage and
            {{indent}}    //   works as an idempotency key for calls to other services.
            {{indent}}    // - Report a failure with StageResult.FailedRetryable or StageResult.FailedPermanent instead of logging
            {{indent}}    //   it and carrying on.
            {{indent}}    // - The task id is context.InstanceDataMutator.Instance.Process.CurrentTask.ElementId.
            {{indent}}    // - Pass each stage as a named method. Its name becomes the step's name in the admin panel.
            {{indent}}    //
            {{indent}}    // pipeline.Stage(FirstStage).Stage(SecondStage);
            {{indent}}    //
            {{indent}}    // private async Task<StageResult> FirstStage(StageContext context)
            {{indent}}    // {
            {{indent}}    //     ...
            {{indent}}    //     return StageResult.Completed();
            {{indent}}    // }

            {{indent}}    throw new global::{{NotImplementedTypeName}}("{{PortInstruction(phase, callName)}}");
            {{indent}}}

            """;
        var member =
            SyntaxFactory.ParseMemberDeclaration(text)
            ?? throw new InvalidOperationException("The generated lifecycle definition did not parse.");
        return member.ReplaceNodes(
            member
                .DescendantNodes()
                .OfType<NameSyntax>()
                // The builder alone, not PipelineBuilder.Lifecycle: the final pass resolves its annotation by metadata
                // name, which spells a nested type with '+'.
                .Where(static name =>
                    name.ToString() is "global::" + BuilderTypeName or "global::" + NotImplementedTypeName
                ),
            static (original, _) =>
                GeneratedTypeReferenceFinalizer
                    .Reference(original.ToString()["global::".Length..])
                    .WithTriviaFrom(original)
        );
    }

    /// <summary>
    /// The explicit implementation as the type's own private method, under <paramref name="name"/>: v9 has no
    /// member for it to implement. The leading trivia, a doc comment included, moves from the return type to the
    /// new modifier.
    /// </summary>
    private static MethodDeclarationSyntax MakePrivate(MethodDeclarationSyntax method, string name)
    {
        var leading = method.GetLeadingTrivia();
        var modifiers = SyntaxFactory.TokenList(
            SyntaxFactory
                .Token(SyntaxKind.PrivateKeyword)
                .WithLeadingTrivia(leading)
                .WithTrailingTrivia(SyntaxFactory.Space)
        );
        return method
            .WithExplicitInterfaceSpecifier(null)
            .WithReturnType(method.ReturnType.WithoutLeadingTrivia())
            .WithModifiers(modifiers)
            .WithIdentifier(SyntaxFactory.Identifier(name).WithTriviaFrom(method.Identifier));
    }

    /// <summary>
    /// The whitespace the method's first token is indented with, so the new member lines up with it.
    /// </summary>
    private static string Indentation(MethodDeclarationSyntax method) =>
        method.GetLeadingTrivia().LastOrDefault(static trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia)).ToString();

    /// <summary>
    /// Whether the member can implement the v9 interface member: a public instance method that returns
    /// <c>void</c>, or an explicit implementation of the Altinn interface. A private or static helper of that
    /// signature cannot, nor can one that returns a value, and a generated public one would collide with it.
    /// </summary>
    private static bool IsImplementation(IMethodSymbol definition) =>
        definition.ExplicitInterfaceImplementations.Any(static member => IsSdkProcessTask(member.ContainingType))
        || (definition.DeclaredAccessibility == Accessibility.Public && !definition.IsStatic && definition.ReturnsVoid);

    private static bool IsImplementation(MethodDeclarationSyntax definition) =>
        definition.ExplicitInterfaceSpecifier is { } explicitInterface
            ? SimpleName(explicitInterface.Name) == InterfaceName
            : definition.Modifiers.Any(SyntaxKind.PublicKeyword)
                && !definition.Modifiers.Any(SyntaxKind.StaticKeyword)
                && definition.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword };

    /// <summary>
    /// Whether the type is the v9 lifecycle builder, <c>PipelineBuilder.Lifecycle</c>.
    /// </summary>
    private static bool IsLifecycleBuilder(ITypeSymbol type) =>
        type
            is INamedTypeSymbol
            {
                Name: PipelineApi.LifecycleVariant,
                ContainingType: { Name: PipelineApi.Builder } builder
            }
        && builder.ContainingNamespace.ToDisplayString() == PipelineApi.Namespace;

    /// <summary>
    /// Whether a written type names the v9 lifecycle builder: <c>PipelineBuilder.Lifecycle</c>, qualified with its
    /// namespace or not.
    /// </summary>
    private static bool IsLifecycleBuilder(TypeSyntax? type) =>
        type switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText == PipelineApi.LifecycleVariant
                && SimpleName(qualified.Left) == PipelineApi.Builder,
            NullableTypeSyntax nullable => IsLifecycleBuilder(nullable.ElementType),
            _ => false,
        };

    private static bool IsSdkProcessTask(INamedTypeSymbol contract) =>
        contract.Name == InterfaceName
        && contract.ContainingNamespace.ToDisplayString() == InterfaceNamespace
        && CSharpSemanticQueries.IsAltinnAppSymbol(contract);

    private static IEnumerable<INamedTypeSymbol> BaseTypes(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    private static bool SameParameterTypes(IMethodSymbol a, IMethodSymbol b) =>
        a.Parameters.Length == b.Parameters.Length
        && a.Parameters.Zip(b.Parameters)
            .All(pair => SymbolEqualityComparer.Default.Equals(pair.First.Type, pair.Second.Type));

    /// <summary>
    /// The declaration of <paramref name="method"/> in the scanned files, or <c>null</c> when it has none there.
    /// </summary>
    private static (ScannedCSharpFile File, MethodDeclarationSyntax Method)? Locate(
        IMethodSymbol method,
        IReadOnlyDictionary<SyntaxTree, ScannedCSharpFile> filesByTree
    )
    {
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            if (
                filesByTree.TryGetValue(reference.SyntaxTree, out var file)
                && file.Root.FindNode(reference.Span) is MethodDeclarationSyntax declaration
            )
            {
                return (file, declaration);
            }
        }

        return null;
    }

    private static bool ListsInterface(TypeDeclarationSyntax type) =>
        (type.BaseList?.Types ?? default).Any(static baseType => SimpleName(baseType.Type) == InterfaceName);

    /// <summary>
    /// Whether the base list names something that is not written like an interface, so may be a base class.
    /// </summary>
    private static bool MayInheritMethods(TypeDeclarationSyntax type) =>
        (type.BaseList?.Types ?? default).Any(static baseType =>
            SimpleName(baseType.Type) is { } name && !(name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]))
        );

    private static string MemberName(MethodDeclarationSyntax method) =>
        method.Parent is TypeDeclarationSyntax type
            ? $"{type.Identifier.Text}.{method.Identifier.Text}"
            : method.Identifier.Text;

    private static string? MemberName(MemberDeclarationSyntax member) =>
        member switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            FieldDeclarationSyntax field => field.Declaration.Variables.FirstOrDefault()?.Identifier.ValueText,
            EventDeclarationSyntax @event => @event.Identifier.ValueText,
            BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
            _ => null,
        };

    /// <summary>
    /// Whether the method's parameters have exactly the given simple type names, in order.
    /// </summary>
    private static bool HasParameterTypes(MethodDeclarationSyntax method, string[] typeNames)
    {
        var parameters = method.ParameterList.Parameters;
        return parameters.Count == typeNames.Length
            && parameters.Zip(typeNames).All(pair => SimpleName(pair.First.Type) == pair.Second);
    }

    /// <summary>
    /// The simple name of a written type: the identifier of a generic or qualified name, without a nullable annotation.
    /// </summary>
    private static string? SimpleName(TypeSyntax? type) =>
        type switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.Text,
            GenericNameSyntax generic => generic.Identifier.Text,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            NullableTypeSyntax nullable => SimpleName(nullable.ElementType),
            PredefinedTypeSyntax predefined => predefined.Keyword.Text,
            _ => null,
        };
}
