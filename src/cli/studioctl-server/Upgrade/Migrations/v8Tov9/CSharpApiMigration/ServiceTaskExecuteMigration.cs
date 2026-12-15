using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>
/// Ports a v8 <c>IServiceTask</c> to the v9 pipeline. v8 called <c>Task&lt;ServiceTaskResult&gt;
/// Execute(ServiceTaskContext)</c>. v9 has no such member: it calls <c>DefineExecute(PipelineBuilder.ServiceTask)</c>,
/// which composes the task's stages, and has no default, so the app stops building until each task has one.
/// </summary>
/// <remarks>
/// <p>A v8 task is one piece of work, which is one stage in v9. The task gets a <c>DefineExecute</c> beside its
/// <c>Execute</c> that runs it as that stage, and <c>Execute</c> takes the <c>StageContext</c>, which has the members
/// of the <c>ServiceTaskContext</c> it took. <c>ServiceTaskContext</c> is <c>StageContext</c> wherever the app names
/// it, so a helper that <c>Execute</c> hands the context to still takes it.</p>
/// <p><c>ServiceTaskResult.FailedAbortProcessNext()</c> becomes <c>FailedPermanent</c>: v9 has no failure that
/// leaves the process waiting for the next request, and a permanent failure is the one the engine does not retry by
/// itself. A resume, by hand, runs the work again. The other v8 results depend on what the app means by them and are left for
/// <see cref="ServiceTaskResultApiDetector"/> to report.</p>
/// <p>A task whose <c>Execute</c> another type overrides or inherits, or that does not return
/// <c>Task&lt;ServiceTaskResult&gt;</c>, is reported instead. Runs before the IServiceTask namespace rewrite, while
/// the v8 compilation still binds the names it looks for. Without a compilation, a type is a v8 service task when
/// its base list names <c>IServiceTask</c>, unless the app declares an interface of that name.</p>
/// </remarks>
internal sealed class ServiceTaskExecuteMigration
{
    private const string V8Namespace = "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks";
    private const string InterfaceName = "IServiceTask";
    private const string ContextName = "ServiceTaskContext";
    private const string StageContextName = "StageContext";
    private const string ResultName = PipelineApi.ServiceTaskResult;
    private const string ExecuteName = "Execute";
    internal const string AbortFactory = "FailedAbortProcessNext";
    private const string PermanentFactory = "FailedPermanent";

    private static readonly string _definition =
        $"public void {PipelineApi.DefineExecute}({PipelineApi.ServiceTaskBuilder} pipeline) => "
        + $"pipeline.{PipelineApi.Stage}({ExecuteName});";

    private readonly CSharpSourceScanner _scanner;

    /// <summary>Marks each <c>FailedAbortProcessNext()</c> call this migration made a <c>FailedPermanent</c> call.</summary>
    internal static SyntaxAnnotation ConvertedAbortCall => FileRewriter.Failure;

    public ServiceTaskExecuteMigration(CSharpSourceScanner scanner)
    {
        _scanner = scanner;
    }

    public MigrationResult Migrate(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var findings = new List<UpgradeFinding>();
        // Snapshot: Update replaces list entries, which would invalidate a live enumerator.
        var files = _scanner.Files.ToArray();
        var app = new AppNames(files);

        var ports = new Dictionary<ScannedCSharpFile, HashSet<MethodDeclarationSyntax>>();
        var inherited = new Dictionary<ISymbol, Inherited>(SymbolEqualityComparer.Default);
        var tasks = new HashSet<TypeDeclarationSyntax>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var type in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                var execute = file.SemanticModel is { } semanticModel
                    ? FindSemantically(file, type, semanticModel, inherited, cancellationToken)
                    : FindSyntactically(file, type, app, findings);
                if (execute is null)
                {
                    continue;
                }

                var parts = Parts(file, type, app, cancellationToken);
                tasks.UnionWith(parts);
                if (!CanPort(file, type, parts, execute, findings))
                {
                    continue;
                }

                if (!ports.TryGetValue(file, out var methods))
                {
                    methods = [];
                    ports[file] = methods;
                }

                methods.Add(execute);
            }
        }

        // A task that inherits a ported Execute inherits the DefineExecute beside it too.
        var ported = ports.Values.SelectMany(static methods => methods).ToHashSet();
        foreach (
            var task in inherited.Values.Where(task =>
                task.Implementation is null || !ported.Contains(task.Implementation)
            )
        )
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "csharp.rewrite.serviceTaskExecute.inherited",
                    $"{Location(task.File, task.Type)}: {task.Name} implements {InterfaceName}.{ExecuteName} through "
                        + $"{task.ImplementedBy}.{ExecuteName}. {Instruction(task.Name)}",
                    [task.File.At(task.Type).Evidence(task.Name)]
                )
            );
        }

        var portedAny = false;
        var failures = new List<string>();
        var v8Uses = new List<string>();
        var ambiguous = new List<string>();
        var underIf = new List<string>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            underIf.AddRange(
                file.Root.DescendantTrivia()
                    .Where(trivia =>
                        trivia.IsKind(SyntaxKind.DisabledTextTrivia)
                        && NamesV8Api(trivia.ToString())
                        && trivia.Token.Parent?.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().Any(tasks.Contains)
                            != true
                    )
                    .Select(trivia =>
                        $"{file.RelativePath}:{trivia.GetLocation().GetLineSpan().StartLinePosition.Line + 1}"
                    )
            );
            var methods = ports.GetValueOrDefault(file) ?? [];
            var rewriter = new FileRewriter(file, app, methods);
            var root = (CompilationUnitSyntax)rewriter.Visit(file.Root);
            v8Uses.AddRange(rewriter.V8Uses);
            ambiguous.AddRange(rewriter.Ambiguous);
            if (!rewriter.Changed)
            {
                continue;
            }

            if (methods.Count > 0)
            {
                root = EnsurePipelineUsing(root, app, methods);
            }

            var updated = _scanner.Update(file, root);
            foreach (var method in methods)
            {
                portedAny = true;
                var type = method.Ancestors().OfType<TypeDeclarationSyntax>().First();
                findings.Add(
                    UpgradeFinding.Changed(
                        "csharp.rewrite.serviceTaskExecute.ported",
                        $"{Location(file, method)}: {type.Identifier.ValueText}.{ExecuteName} runs as the task's one stage, "
                            + $"from the {PipelineApi.DefineExecute} added beside it, and takes the {StageContextName}",
                        [file.At(method).Evidence($"{type.Identifier.ValueText}.{ExecuteName}")]
                    )
                );
            }

            failures.AddRange(
                updated.Root.GetAnnotatedNodes(FileRewriter.Failure).Select(node => updated.At(node).Format())
            );
            if (rewriter.RenamedContext && methods.Count == 0)
            {
                findings.Add(
                    UpgradeFinding.Changed(
                        "csharp.rewrite.serviceTaskExecute.contextRenamed",
                        $"{updated.RelativePath}: {ContextName} is {StageContextName}",
                        [UpgradeEvidence.InApp(updated.RelativePath, 0, ContextName)]
                    )
                );
            }
        }

        if (failures.Count > 0)
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "csharp.rewrite.serviceTaskExecute.abortConverted",
                    $"ServiceTaskResult.{AbortFactory}() is {PermanentFactory}(...) in {string.Join(", ", failures)}. v9 has "
                        + "no failure that waits for the next process/next: the task fails, and the process stays on it. "
                        + "Write in the message why the task failed."
                )
            );
        }

        if (ambiguous.Count > 0)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "csharp.rewrite.serviceTaskExecute.ambiguousContext",
                    $"{string.Join(", ", ambiguous)}: {ContextName} here may be the v8 type, which is {StageContextName} "
                        + "in v9, or a member of the app's with that name, which cannot be told apart without a "
                        + $"compilation of the app. Where it is the type, write {StageContextName}."
                )
            );
        }

        if (underIf.Count > 0)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "csharp.rewrite.serviceTaskExecute.underIf",
                    $"{string.Join(", ", underIf)}: code under #if that this build leaves out names {ContextName} or "
                        + $"{AbortFactory}, and the upgrade did not change it. In v9, {ContextName} is {StageContextName}, "
                        + $"and {AbortFactory}() is {PermanentFactory}(message)."
                )
            );
        }

        if (v8Uses.Count > 0)
        {
            findings.Add(
                UpgradeFinding.Manual(
                    "csharp.rewrite.serviceTaskExecute.v8Uses",
                    $"{string.Join(", ", v8Uses.Distinct(StringComparer.Ordinal))}: creates a {ContextName}, or runs another task's {InterfaceName}."
                        + $"{ExecuteName}. v9 has neither: the engine makes the {StageContextName}, with the workflow and "
                        + "step it belongs to, and a task's work runs only as stages of its own pipeline. Move the work "
                        + "both tasks share into a method or service they both call."
                )
            );
        }

        if (portedAny)
        {
            findings.Add(
                UpgradeFinding.Warning(
                    "csharp.rewrite.serviceTaskExecute.idempotency",
                    "v9 can run a stage more than once: after an error, after a FailedRetryable, or after a restart. "
                        + "Check that each ported Execute is safe to run again, and give a call to another service that "
                        + "must happen once context.StepId as its idempotency key."
                )
            );
        }

        return new MigrationResult(findings: findings);
    }

    /// <summary>
    /// The type's own <c>Execute</c> that implements the v8 interface, resolved through the compilation. A task that
    /// gets it from elsewhere, such as a base class, is reported, once per task.
    /// </summary>
    private static MethodDeclarationSyntax? FindSemantically(
        ScannedCSharpFile file,
        TypeDeclarationSyntax type,
        SemanticModel semanticModel,
        Dictionary<ISymbol, Inherited> inherited,
        CancellationToken cancellationToken
    )
    {
        if (
            semanticModel.GetDeclaredSymbol(type, cancellationToken) is not { } symbol
            || symbol.AllInterfaces.FirstOrDefault(IsV8ServiceTask) is not { } contract
            || contract.GetMembers(ExecuteName).OfType<IMethodSymbol>().FirstOrDefault() is not { } member
            || symbol.FindImplementationForInterfaceMember(member) is not IMethodSymbol implementation
        )
        {
            return null;
        }

        var declaration = implementation
            .DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(cancellationToken))
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault();
        if (declaration is not null && declaration.Parent == type)
        {
            return declaration;
        }

        // A partial type: another declaration holds the method and ports it.
        if (SymbolEqualityComparer.Default.Equals(implementation.ContainingType, symbol))
        {
            return null;
        }

        inherited.TryAdd(
            symbol,
            new Inherited(file, type, symbol.Name, implementation.ContainingType.Name, declaration)
        );
        return null;
    }

    /// <summary>A task that gets its <c>Execute</c> from another type, reported unless that one is ported.</summary>
    private sealed record Inherited(
        ScannedCSharpFile File,
        TypeDeclarationSyntax Type,
        string Name,
        string ImplementedBy,
        MethodDeclarationSyntax? Implementation
    );

    /// <summary>Every declaration of the type: one, or each part of a partial type.</summary>
    private static IReadOnlyList<TypeDeclarationSyntax> Parts(
        ScannedCSharpFile file,
        TypeDeclarationSyntax type,
        AppNames app,
        CancellationToken cancellationToken
    )
    {
        if (!type.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            return [type];
        }

        if (file.SemanticModel?.GetDeclaredSymbol(type, cancellationToken) is { } symbol)
        {
            return symbol
                .DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(cancellationToken))
                .OfType<TypeDeclarationSyntax>()
                .ToList();
        }

        var key = TypeKey(type);
        return app.PartialTasks.Where(part => TypeKey(part) == key).Append(type).Distinct().ToList();
    }

    /// <summary>
    /// Without a compilation: the type's own <c>Execute(ServiceTaskContext)</c> when its base list names
    /// <c>IServiceTask</c>.
    /// </summary>
    private static MethodDeclarationSyntax? FindSyntactically(
        ScannedCSharpFile file,
        TypeDeclarationSyntax type,
        AppNames app,
        List<UpgradeFinding> findings
    )
    {
        var listsInterface =
            type.BaseList?.Types.Any(static baseType => SimpleName(baseType.Type) == InterfaceName) ?? false;
        if (!listsInterface && !(type.Modifiers.Any(SyntaxKind.PartialKeyword) && app.PartialTasks.Contains(type)))
        {
            return null;
        }

        var executes = type
            .Members.OfType<MethodDeclarationSyntax>()
            .Where(method => IsV8Execute(method, app))
            .ToList();
        if (app.DeclaresInterface)
        {
            if (executes.Count > 0)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "csharp.rewrite.serviceTaskExecute.ambiguousInterface",
                        $"{Location(file, type)}: {type.Identifier.ValueText} may implement the Altinn {InterfaceName} or "
                            + "the app's own interface of that name, which cannot be told apart without a compilation of "
                            + $"the app. If it implements the Altinn one: {Instruction(type.Identifier.ValueText)}",
                        [file.At(type).Evidence(type.Identifier.ValueText)]
                    )
                );
            }

            return null;
        }

        if (executes.Count == 0)
        {
            // A v9 task composes its pipeline instead, and a partial task may hold Execute in another declaration.
            if (
                listsInterface
                && !type.Modifiers.Any(SyntaxKind.PartialKeyword)
                && !HasMember(type, PipelineApi.DefineExecute)
                && ImportsV8Namespace(file)
            )
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "csharp.rewrite.serviceTaskExecute.mayInherit",
                        $"{Location(file, type)}: {type.Identifier.ValueText} lists {InterfaceName} but declares no "
                            + $"{ExecuteName}({ContextName}), so a base class may hold it, which cannot be followed without "
                            + $"a compilation of the app. If it does: {Instruction(type.Identifier.ValueText)}",
                        [file.At(type).Evidence(type.Identifier.ValueText)]
                    )
                );
            }

            return null;
        }

        return executes.FirstOrDefault(static method => method.ExplicitInterfaceSpecifier is not null) ?? executes[0];
    }

    /// <summary>
    /// Whether the method can run as the task's one stage as it is, and the to-do when it cannot.
    /// </summary>
    private static bool CanPort(
        ScannedCSharpFile file,
        TypeDeclarationSyntax type,
        IReadOnlyList<TypeDeclarationSyntax> parts,
        MethodDeclarationSyntax method,
        List<UpgradeFinding> findings
    )
    {
        string? reason = null;
        if (parts.Any(part => HasMember(part, PipelineApi.DefineExecute)))
        {
            reason = $"It declares a {PipelineApi.DefineExecute} already.";
        }
        else if (
            method.Modifiers.Any(static modifier =>
                modifier.IsKind(SyntaxKind.VirtualKeyword)
                || modifier.IsKind(SyntaxKind.OverrideKeyword)
                || modifier.IsKind(SyntaxKind.AbstractKeyword)
                || modifier.IsKind(SyntaxKind.StaticKeyword)
            ) || (method.Body is null && method.ExpressionBody is null)
        )
        {
            reason = $"Other types may override or inherit its {ExecuteName}.";
        }
        else if (!ReturnsTaskOfResult(method.ReturnType))
        {
            reason = $"Its {ExecuteName} returns {method.ReturnType}, and a stage returns Task<{ResultName}>.";
        }
        else if (
            parts
                .SelectMany(static part => part.Members.OfType<MethodDeclarationSyntax>())
                .Count(other => other.Identifier.ValueText == ExecuteName && other.ParameterList.Parameters.Count == 1)
            > 1
        )
        {
            reason = $"It declares more than one {ExecuteName} with one parameter.";
        }
        else if (
            parts.Any(static part =>
                part.DescendantTrivia()
                    .Any(static trivia =>
                        trivia.IsKind(SyntaxKind.DisabledTextTrivia) && NamesV8Api(trivia.ToString(), ExecuteName)
                    )
            )
        )
        {
            reason =
                $"It has code under #if that this build leaves out, which names {ExecuteName}, {ContextName} or "
                + $"{AbortFactory}. The upgrade can port only the code this build compiles.";
        }

        if (reason is null)
        {
            return true;
        }

        findings.Add(
            UpgradeFinding.Manual(
                "csharp.rewrite.serviceTaskExecute.notPorted",
                $"{Location(file, method)}: {type.Identifier.ValueText}.{ExecuteName} was not ported: v9's "
                    + $"{InterfaceName} has no {ExecuteName}. {reason} {Instruction(type.Identifier.ValueText)}",
                [file.At(method).Evidence($"{type.Identifier.ValueText}.{ExecuteName}")]
            )
        );
        return false;
    }

    private static string Instruction(string typeName) =>
        $"Give {typeName} a {PipelineApi.DefineExecute}({PipelineApi.ServiceTaskBuilder} pipeline) that runs the "
        + $"work as stages, as in pipeline.{PipelineApi.Stage}({ExecuteName}) with {ExecuteName} taking a "
        + $"{StageContextName} and returning Task<{ResultName}>.";

    private static bool IsV8Execute(MethodDeclarationSyntax method, AppNames app) =>
        method.Identifier.ValueText == ExecuteName
        && method.ParameterList.Parameters.Count == 1
        && SimpleName(method.ParameterList.Parameters[0].Type) == ContextName
        && !app.DeclaresContext
        && (
            method.ExplicitInterfaceSpecifier is null
            || SimpleName(method.ExplicitInterfaceSpecifier.Name) == InterfaceName
        );

    private static bool ReturnsTaskOfResult(TypeSyntax type) =>
        RightmostName(type) is GenericNameSyntax { Identifier.ValueText: "Task" } task
        && task.TypeArgumentList.Arguments is [var argument]
        && SimpleName(argument) == ResultName;

    private static bool HasMember(TypeDeclarationSyntax type, string name) =>
        type.Members.Any(member =>
            member switch
            {
                MethodDeclarationSyntax method => method.Identifier.ValueText == name,
                PropertyDeclarationSyntax property => property.Identifier.ValueText == name,
                EventDeclarationSyntax @event => @event.Identifier.ValueText == name,
                BaseFieldDeclarationSyntax field => field.Declaration.Variables.Any(v =>
                    v.Identifier.ValueText == name
                ),
                BaseTypeDeclarationSyntax nested => nested.Identifier.ValueText == name,
                DelegateDeclarationSyntax @delegate => @delegate.Identifier.ValueText == name,
                _ => false,
            }
        );

    private static bool ImportsV8Namespace(ScannedCSharpFile file) =>
        file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(static directive => IsV8Using(directive));

    private static bool IsV8Using(UsingDirectiveSyntax directive) =>
        directive.Alias is null && directive.Name?.ToString() == V8Namespace;

    private static bool IsV8ServiceTask(INamedTypeSymbol type) => IsV8Type(type, InterfaceName);

    private static bool IsV8Type(ISymbol? symbol, string name) =>
        symbol is INamedTypeSymbol type
        && type.Name == name
        && type.ContainingNamespace.ToDisplayString() == V8Namespace
        && CSharpSemanticQueries.IsAltinnAppSymbol(type);

    /// <summary>
    /// Adds <c>using Altinn.App.Core.Features.Process;</c> when no using brings the namespace of the stage context
    /// and builder into scope of every ported method, either directly or through the v8 namespace, which the
    /// IServiceTask namespace rewrite moves to it. A using inside a namespace block counts only for that block.
    /// </summary>
    private static CompilationUnitSyntax EnsurePipelineUsing(
        CompilationUnitSyntax root,
        AppNames app,
        IReadOnlyCollection<MethodDeclarationSyntax> methods
    )
    {
        var inScope =
            app.GlobalPipelineUsing
            || root.Usings.Any(IsPipelineUsing)
            || methods.All(static method =>
                method
                    .Ancestors()
                    .OfType<BaseNamespaceDeclarationSyntax>()
                    .Any(static block => block.Usings.Any(IsPipelineUsing))
            );
        if (inScope)
        {
            return root;
        }

        var directive = SyntaxFactory
            .UsingDirective(SyntaxFactory.ParseName(PipelineApi.Namespace).WithLeadingTrivia(SyntaxFactory.Space))
            .WithTrailingTrivia(SyntaxFactory.EndOfLine(EndOfLine(root)));
        return root.AddUsings(directive);
    }

    private static bool IsPipelineUsing(UsingDirectiveSyntax directive) =>
        directive.Alias is null
        && directive.StaticKeyword.IsKind(SyntaxKind.None)
        && directive.Name?.ToString() is V8Namespace or PipelineApi.Namespace;

    private static string EndOfLine(SyntaxNode root) =>
        root.DescendantTrivia().FirstOrDefault(static trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia)).ToString()
            is { Length: > 0 } endOfLine
            ? endOfLine
            : "\n";

    private static NameSyntax? RightmostName(TypeSyntax? type) =>
        type switch
        {
            QualifiedNameSyntax qualified => qualified.Right,
            AliasQualifiedNameSyntax alias => alias.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };

    private static string? SimpleName(TypeSyntax? type) =>
        RightmostName(type) is SimpleNameSyntax simple ? simple.Identifier.ValueText : null;

    /// <summary>Whether text the parser could not read, such as code under #if, names a v8 service task API.</summary>
    private static bool NamesV8Api(string text, params string[] more) =>
        more.Append(ContextName).Append(AbortFactory).Any(name => text.Contains(name, StringComparison.Ordinal));

    /// <summary>
    /// The type's name with its namespace, containing types and number of type parameters, which every part of a
    /// partial type shares.
    /// </summary>
    private static string TypeKey(TypeDeclarationSyntax type) =>
        string.Join(
            ".",
            type.AncestorsAndSelf()
                .Reverse()
                .Select(static node =>
                    node switch
                    {
                        BaseNamespaceDeclarationSyntax ns => string.Join(
                            ".",
                            ns.Name.DescendantNodesAndSelf()
                                .OfType<IdentifierNameSyntax>()
                                .Select(static name => name.Identifier.ValueText)
                        ),
                        TypeDeclarationSyntax t => $"{t.Identifier.ValueText}`{t.Arity}",
                        _ => null,
                    }
                )
                .OfType<string>()
        );

    private static string Location(ScannedCSharpFile file, SyntaxNode node) => file.At(node).Format();

    /// <summary>
    /// What the app's source declares, for the syntax fallback.
    /// </summary>
    private sealed class AppNames
    {
        public AppNames(IReadOnlyList<ScannedCSharpFile> files)
        {
            var declared = files
                .SelectMany(static file => file.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                .Select(static type => type.Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal);
            DeclaresInterface = declared.Contains(InterfaceName);
            var types = files
                .SelectMany(static file => file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                .ToList();
            var bases = types
                .GroupBy(static type => type.Identifier.ValueText, StringComparer.Ordinal)
                .ToDictionary(
                    static group => group.Key,
                    static group =>
                        group
                            .SelectMany(static type => type.BaseList?.Types ?? [])
                            .Select(static baseType => SimpleName(baseType.Type))
                            .OfType<string>()
                            .ToList(),
                    StringComparer.Ordinal
                );
            NotTasks = bases
                .Where(type => !type.Value.Any(name => name == InterfaceName || bases.ContainsKey(name)))
                .Select(static type => type.Key)
                .ToHashSet(StringComparer.Ordinal);
            DeclaresContext = declared.Contains(ContextName);
            DeclaresResult = declared.Contains(ResultName);
            var aliases = files
                .SelectMany(static file => file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>())
                .Select(static directive => directive.Alias?.Name.Identifier.ValueText)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            DeclaresBuilder = declared.Contains(PipelineApi.Builder) || aliases.Contains(PipelineApi.Builder);
            DeclaresStageContext = declared.Contains(StageContextName) || aliases.Contains(StageContextName);
            // A name declared anywhere, as a member, local, parameter, pattern or query range variable, may be what a call
            // through that name means.
            NamesAResultMember = files
                .SelectMany(static file => file.Root.DescendantTokens())
                .Any(static token =>
                    token.IsKind(SyntaxKind.IdentifierToken)
                    && token.ValueText == ResultName
                    && token.Parent is not (SimpleNameSyntax or BaseTypeDeclarationSyntax)
                );

            // A partial type lists the interface in one declaration and may hold Execute in another.
            var partialTaskNames = files
                .SelectMany(static file => file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                .Where(static type =>
                    type.Modifiers.Any(SyntaxKind.PartialKeyword)
                    && (
                        type.BaseList?.Types.Any(static baseType => SimpleName(baseType.Type) == InterfaceName) ?? false
                    )
                )
                .Select(TypeKey)
                .ToHashSet(StringComparer.Ordinal);
            PartialTasks = files
                .SelectMany(static file => file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                .Where(type => partialTaskNames.Contains(TypeKey(type)))
                .ToHashSet();

            GlobalUsings = files
                .SelectMany(static file => file.Root.Usings)
                .Where(static directive => directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                .ToList();
            GlobalPipelineUsing = GlobalUsings.Any(static directive =>
                directive.Alias is null && directive.Name?.ToString() is V8Namespace or PipelineApi.Namespace
            );
        }

        public bool DeclaresInterface { get; }

        /// <summary>
        /// The app's types that cannot be service tasks: none of their declarations lists <c>IServiceTask</c> or another
        /// of the app's types as a base.
        /// </summary>
        public IReadOnlySet<string> NotTasks { get; }

        /// <summary>The <c>global using</c> directives in all the app's files, which apply in every file.</summary>
        public IReadOnlyList<UsingDirectiveSyntax> GlobalUsings { get; }

        public bool DeclaresContext { get; }

        public bool DeclaresResult { get; }

        /// <summary>
        /// Whether the app declares something other than a type named <c>ServiceTaskResult</c>, such as a member,
        /// variable or range variable, which a call through that name may mean instead of the v8 type.
        /// </summary>
        public bool NamesAResultMember { get; }

        /// <summary>Whether the app has a type named <c>PipelineBuilder</c> of its own, which the short name would mean.</summary>
        public bool DeclaresBuilder { get; }

        /// <summary>Whether the app has a type named <c>StageContext</c> of its own, which the short name would mean.</summary>
        public bool DeclaresStageContext { get; }

        public HashSet<TypeDeclarationSyntax> PartialTasks { get; }

        /// <summary>
        /// Whether a global using in the app's source brings the pipeline namespace, or the v8 one, into scope.
        /// </summary>
        public bool GlobalPipelineUsing { get; }
    }

    /// <summary>
    /// Rewrites one file: the <c>ServiceTaskContext</c> references, the <c>FailedAbortProcessNext()</c> calls, and
    /// the <c>Execute</c> methods to port, each with a <c>DefineExecute</c> before it.
    /// </summary>
    private sealed class FileRewriter(ScannedCSharpFile file, AppNames app, IReadOnlySet<MethodDeclarationSyntax> ports)
        : CSharpSyntaxRewriter
    {
        private readonly SemanticModel? _semanticModel = file.SemanticModel;
        private readonly string _endOfLine = EndOfLine(file.Root);

        public bool Changed { get; private set; }

        public bool RenamedContext { get; private set; }

        /// <summary>Where the file creates a v8 context or calls a v8 task's <c>Execute</c> through the interface.</summary>
        public List<string> V8Uses { get; } = [];

        /// <summary>
        /// Without a compilation: where an expression names <c>ServiceTaskContext</c>, which may be the v8 type or a
        /// member of the app's, and is left as it is.
        /// </summary>
        public List<string> Ambiguous { get; } = [];

        /// <summary>
        /// Marks the <c>FailedAbortProcessNext()</c> calls that became <c>FailedPermanent</c>, so that their lines are
        /// read from the rewritten file.
        /// </summary>
        public static SyntaxAnnotation Failure { get; } = new(nameof(ServiceTaskExecuteMigration));

        public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node) =>
            WithDefinitions(node, (ClassDeclarationSyntax?)base.VisitClassDeclaration(node));

        public override SyntaxNode? VisitRecordDeclaration(RecordDeclarationSyntax node) =>
            WithDefinitions(node, (RecordDeclarationSyntax?)base.VisitRecordDeclaration(node));

        public override SyntaxNode? VisitStructDeclaration(StructDeclarationSyntax node) =>
            WithDefinitions(node, (StructDeclarationSyntax?)base.VisitStructDeclaration(node));

        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            var visited = (MethodDeclarationSyntax?)base.VisitMethodDeclaration(node) ?? node;
            if (!ports.Contains(node) || visited.ExplicitInterfaceSpecifier is null)
            {
                return visited;
            }

            // An explicit implementation of the v8 member implements nothing in v9: the stage calls it as the type's own.
            // With attributes, the method's leading trivia is theirs; the modifier takes what was before the signature.
            var leading =
                visited.Modifiers.Count > 0
                    ? visited.Modifiers[0].LeadingTrivia
                    : visited.ReturnType.GetLeadingTrivia();
            Changed = true;
            return visited
                .WithExplicitInterfaceSpecifier(null)
                .WithReturnType(visited.ReturnType.WithoutLeadingTrivia())
                .WithModifiers(
                    SyntaxFactory
                        .TokenList(
                            SyntaxFactory
                                .Token(SyntaxKind.PrivateKeyword)
                                .WithLeadingTrivia(leading)
                                .WithTrailingTrivia(SyntaxFactory.Space)
                        )
                        .AddRange(
                            visited.Modifiers.Select(static modifier =>
                                modifier.WithoutTrivia().WithTrailingTrivia(SyntaxFactory.Space)
                            )
                        )
                );
        }

        public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node)
        {
            if (node.Right.Identifier.ValueText == ContextName && IsContext(node.Right))
            {
                MarkContextRenamed();
                return SyntaxFactory.ParseName($"{PipelineApi.Namespace}.{StageContextName}").WithTriviaFrom(node);
            }

            // The namespace rewrite moves usings; a name written with the v8 namespace moves here.
            if (
                node.Right.Identifier.ValueText is InterfaceName or ResultName
                && node.Left.ToString().Replace("global::", "", StringComparison.Ordinal) == V8Namespace
                && (
                    _semanticModel is null
                    || IsV8Type(_semanticModel.GetSymbolInfo(node).Symbol, node.Right.Identifier.ValueText)
                )
            )
            {
                Changed = true;
                var prefix = node.Left.ToString().StartsWith("global::", StringComparison.Ordinal) ? "global::" : "";
                return SyntaxFactory
                    .ParseName($"{prefix}{PipelineApi.Namespace}.{node.Right.Identifier.ValueText}")
                    .WithTriviaFrom(node);
            }

            return base.VisitQualifiedName(node);
        }

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            // In an expression, as in V8Namespace.ServiceTaskResult.Success(), the name is a member access.
            var name = node.Name.Identifier.ValueText;
            if (
                name is InterfaceName or ResultName
                && node.Expression.ToString().Replace("global::", "", StringComparison.Ordinal) == V8Namespace
                && (_semanticModel is null || IsV8Type(_semanticModel.GetSymbolInfo(node).Symbol, name))
            )
            {
                Changed = true;
                var prefix = node.Expression.ToString().StartsWith("global::", StringComparison.Ordinal)
                    ? "global::"
                    : "";
                return SyntaxFactory.ParseExpression($"{prefix}{PipelineApi.Namespace}.{name}").WithTriviaFrom(node);
            }

            return base.VisitMemberAccessExpression(node);
        }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            var isMemberName = node.Parent switch
            {
                MemberAccessExpressionSyntax access => access.Name == node,
                NameColonSyntax or NameEqualsSyntax => true,
                _ => false,
            };
            if (node.Identifier.ValueText == ContextName && !isMemberName && !IsAliasUse(node) && IsContext(node))
            {
                if (_semanticModel is null && !SyntaxFacts.IsInTypeOnlyContext(node))
                {
                    Ambiguous.Add(Location(file, node));
                    return base.VisitIdentifierName(node);
                }

                MarkContextRenamed();
                return app.DeclaresStageContext
                    ? GeneratedTypeReferenceFinalizer
                        .Reference($"{PipelineApi.Namespace}.{StageContextName}")
                        .WithTriviaFrom(node)
                    : node.WithIdentifier(SyntaxFactory.Identifier(StageContextName).WithTriviaFrom(node.Identifier));
            }

            return base.VisitIdentifierName(node);
        }

        public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
        {
            if (
                RightmostName(node.Type) is SimpleNameSyntax name
                && name.Identifier.ValueText == ContextName
                && IsContext(name)
            )
            {
                V8Uses.Add(Location(file, node));
            }

            return base.VisitObjectCreationExpression(node);
        }

        public override SyntaxNode? VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax node)
        {
            if (
                _semanticModel is { } semanticModel
                    ? IsV8Type(semanticModel.GetTypeInfo(node).Type, ContextName)
                    : !app.DeclaresContext && SimpleName(TargetType(node)) == ContextName
            )
            {
                V8Uses.Add(Location(file, node));
            }

            return base.VisitImplicitObjectCreationExpression(node);
        }

        /// <summary>
        /// The type a target-typed <c>new()</c> creates, where its declaration or the member it returns from says.
        /// </summary>
        private static TypeSyntax? TargetType(ImplicitObjectCreationExpressionSyntax node) =>
            node.Parent switch
            {
                EqualsValueClauseSyntax
                {
                    Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax variables }
                } => variables.Type,
                EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => property.Type,
                ReturnStatementSyntax or ArrowExpressionClauseSyntax => node.Ancestors()
                    .FirstOrDefault(static ancestor =>
                        ancestor
                            is AnonymousFunctionExpressionSyntax
                                or MethodDeclarationSyntax
                                or LocalFunctionStatementSyntax
                                or PropertyDeclarationSyntax
                    ) switch
                {
                    MethodDeclarationSyntax method when !method.Modifiers.Any(SyntaxKind.AsyncKeyword) =>
                        method.ReturnType,
                    LocalFunctionStatementSyntax function when !function.Modifiers.Any(SyntaxKind.AsyncKeyword) =>
                        function.ReturnType,
                    PropertyDeclarationSyntax property => property.Type,
                    _ => null,
                },
                _ => null,
            };

        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            if (
                _semanticModel is { } semanticModel
                    ? semanticModel.GetSymbolInfo(node).Symbol is IMethodSymbol { Name: ExecuteName } called
                        && IsV8Type(called.ContainingType, InterfaceName)
                    : CallsExecuteOnATask(node)
            )
            {
                V8Uses.Add(Location(file, node));
            }

            var visited = (InvocationExpressionSyntax?)base.VisitInvocationExpression(node) ?? node;
            if (!IsAbortFactoryCall(node))
            {
                return visited;
            }

            var typeName = node.Ancestors().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
            var message = typeName is null ? "The service task failed." : $"{typeName} failed.";
            var argument = SyntaxFactory.Argument(
                SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(message))
            );
            var expression = visited.Expression switch
            {
                MemberAccessExpressionSyntax access => access.WithName(
                    SyntaxFactory.IdentifierName(PermanentFactory).WithTriviaFrom(access.Name)
                ),
                IdentifierNameSyntax identifier => SyntaxFactory
                    .IdentifierName(PermanentFactory)
                    .WithTriviaFrom(identifier),
                var other => other,
            };
            Changed = true;
            return visited
                .WithExpression(expression)
                .WithArgumentList(visited.ArgumentList.WithArguments(SyntaxFactory.SingletonSeparatedList(argument)))
                .WithAdditionalAnnotations(Failure);
        }

        /// <summary>
        /// Without a compilation: a call <c>x.Execute(context)</c>, whatever <c>x</c> is, whose one argument the
        /// enclosing member declares as a <c>ServiceTaskContext</c> parameter or variable.
        /// </summary>
        private bool CallsExecuteOnATask(InvocationExpressionSyntax invocation)
        {
            if (
                app.DeclaresContext
                || invocation.Expression
                    is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: ExecuteName } access
                || invocation.ArgumentList.Arguments.Count != 1
                || invocation.ArgumentList.Arguments[0].Expression is not IdentifierNameSyntax argument
                || invocation.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault() is not { } member
            )
            {
                return false;
            }

            if (ReceiverType(access.Expression, member) is { } receiverType && app.NotTasks.Contains(receiverType))
            {
                return false;
            }

            var name = argument.Identifier.ValueText;
            return member
                .DescendantNodes()
                .Any(node =>
                    node switch
                    {
                        ParameterSyntax parameter => parameter.Identifier.ValueText == name
                            && SimpleName(parameter.Type) == ContextName,
                        VariableDeclarationSyntax variables => SimpleName(variables.Type) == ContextName
                            && variables.Variables.Any(v => v.Identifier.ValueText == name),
                        _ => false,
                    }
                );
        }

        /// <summary>
        /// The short name of the type a receiver is, where the source says: a type name, an object it creates, or a
        /// parameter, primary constructor parameter, local, field or property declared with a type.
        /// </summary>
        private static string? ReceiverType(ExpressionSyntax receiver, MemberDeclarationSyntax member)
        {
            if (receiver is ObjectCreationExpressionSyntax creation)
            {
                return SimpleName(creation.Type);
            }

            if (receiver is not IdentifierNameSyntax { Identifier.ValueText: var name })
            {
                return null;
            }

            var declared = member
                .DescendantNodes()
                .Concat(member.Parent?.ChildNodes() ?? [])
                .Concat((member.Parent as TypeDeclarationSyntax)?.ParameterList?.Parameters ?? [])
                .Select(node =>
                    node switch
                    {
                        ParameterSyntax parameter when parameter.Identifier.ValueText == name => parameter.Type,
                        VariableDeclarationSyntax variables
                            when variables.Variables.Any(v => v.Identifier.ValueText == name) => variables.Type,
                        FieldDeclarationSyntax field
                            when field.Declaration.Variables.Any(v => v.Identifier.ValueText == name) => field
                            .Declaration
                            .Type,
                        PropertyDeclarationSyntax property when property.Identifier.ValueText == name => property.Type,
                        _ => null,
                    }
                )
                .OfType<TypeSyntax>()
                .ToList();
            return declared.Count switch
            {
                0 => name,
                1 when !declared[0].IsVar => SimpleName(declared[0]),
                _ => null,
            };
        }

        private void MarkContextRenamed()
        {
            Changed = true;
            RenamedContext = true;
        }

        /// <summary>
        /// Whether the name is an alias, as in <c>using ServiceTaskContext = ...;</c>: the alias's target is renamed,
        /// and the alias keeps its name.
        /// </summary>
        private bool IsAliasUse(IdentifierNameSyntax name) =>
            _semanticModel is { } semanticModel
                ? semanticModel.GetAliasInfo(name) is not null
                : UsingsInScope(name)
                    .Any(static directive => directive.Alias?.Name.Identifier.ValueText == ContextName);

        /// <summary>
        /// The usings that apply where the node is: the app's global ones, the file's, and those of the namespaces
        /// around it.
        /// </summary>
        private IEnumerable<UsingDirectiveSyntax> UsingsInScope(SyntaxNode node) =>
            app
                .GlobalUsings.Concat(file.Root.Usings)
                .Concat(
                    node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().SelectMany(static block => block.Usings)
                );

        private bool IsContext(SimpleNameSyntax name) =>
            _semanticModel is { } semanticModel
                ? IsV8Type(semanticModel.GetSymbolInfo(name).Symbol, ContextName)
                : !app.DeclaresContext;

        private bool IsAbortFactoryCall(InvocationExpressionSyntax invocation)
        {
            if (invocation.ArgumentList.Arguments.Count != 0)
            {
                return false;
            }

            if (_semanticModel is { } semanticModel)
            {
                return semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol method
                    && method.Name == AbortFactory
                    && IsV8Type(method.ContainingType, ResultName);
            }

            return invocation.Expression is MemberAccessExpressionSyntax access
                && access.Name.Identifier.ValueText == AbortFactory
                && access.Expression is NameSyntax receiver
                && SimpleName(receiver) == ResultName
                && !app.DeclaresResult
                && !app.NamesAResultMember
                && !UsingsInScope(invocation)
                    .Any(static directive =>
                        directive.Alias?.Name.Identifier.ValueText == ResultName
                        && directive.Name?.ToString().Replace("global::", "", StringComparison.Ordinal)
                            != $"{V8Namespace}.{ResultName}"
                    );
        }

        private static MemberDeclarationSyntax Definition(AppNames app)
        {
            var definition =
                SyntaxFactory.ParseMemberDeclaration(_definition) as MethodDeclarationSyntax
                ?? throw new InvalidOperationException("The DefineExecute declaration does not parse.");
            if (!app.DeclaresBuilder)
            {
                return definition;
            }

            var parameter = definition.ParameterList.Parameters[0];
            if (parameter.Type is not { } shortName)
            {
                return definition;
            }

            var type = GeneratedTypeReferenceFinalizer
                .Reference($"{PipelineApi.Namespace}.{PipelineApi.ServiceTaskBuilder}")
                .WithTriviaFrom(shortName);
            return definition.ReplaceNode(parameter, parameter.WithType(type));
        }

        /// <summary>
        /// Puts a <c>DefineExecute</c> before each ported <c>Execute</c> of the type, with the blank line and
        /// indentation the method had, and a blank line between the two.
        /// </summary>
        private T? WithDefinitions<T>(T original, T? visited)
            where T : TypeDeclarationSyntax
        {
            if (visited is null)
            {
                return visited;
            }

            var ported = original.Members.OfType<MethodDeclarationSyntax>().Where(ports.Contains).ToList();
            if (ported.Count == 0)
            {
                return visited;
            }

            var members = new List<MemberDeclarationSyntax>();
            var index = 0;
            foreach (var member in visited.Members)
            {
                var originalMember = original.Members[index++];
                if (originalMember is MethodDeclarationSyntax method && ports.Contains(method))
                {
                    var leading = member.GetLeadingTrivia();
                    var prefix = leading
                        .TakeWhile(static trivia =>
                            trivia.IsKind(SyntaxKind.EndOfLineTrivia) || trivia.IsKind(SyntaxKind.WhitespaceTrivia)
                        )
                        .ToList();
                    var indentation = leading
                        .LastOrDefault(static trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
                        .ToString();
                    if (prefix.Count == 0 || !prefix[^1].IsKind(SyntaxKind.WhitespaceTrivia))
                    {
                        prefix.Add(SyntaxFactory.Whitespace(indentation));
                    }

                    var definition = Definition(app)
                        .WithLeadingTrivia(prefix)
                        .WithTrailingTrivia(SyntaxFactory.EndOfLine(_endOfLine));
                    members.Add(definition);
                    members.Add(
                        member.WithLeadingTrivia(
                            new[] { SyntaxFactory.EndOfLine(_endOfLine) }.Concat(
                                leading.SkipWhile(static trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                            )
                        )
                    );
                    Changed = true;
                    continue;
                }

                members.Add(member);
            }

            return (T)visited.WithMembers(SyntaxFactory.List(members));
        }
    }
}
