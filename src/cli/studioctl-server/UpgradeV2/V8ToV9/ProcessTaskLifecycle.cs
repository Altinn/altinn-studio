using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// v8 called <c>Start</c>, <c>End</c> and <c>Abandon</c> of an <c>IProcessTask</c>, each
/// <c>(string taskId, Instance instance)</c>, as the process moved. v9 has no such members: a task composes the work of
/// each phase as stages in <c>DefineStart</c>, <c>DefineEnd</c> and <c>DefineAbandon</c>, and the defaults compose
/// nothing, so a v8 method would compile and then silently not run.
/// </summary>
/// <remarks>
/// A method that does nothing is deleted, unless the app may call or override it. A method that does work is not
/// wrapped as one stage, which would write behind the stage's data mutator and repeat every call on a retry. It gets a
/// <c>Define</c> method beside it that stops the build with <c>#error</c> and says how to port the work, and throws
/// until it is ported, so the app does not start if only the <c>#error</c> is removed. An explicit implementation
/// becomes a private method, since v9 has no member for it to implement.
/// <para>
/// With the project the compiler says which method implements the member, also through a base class. Without it, a
/// type is a task when it lists the interface, which the code imports from the app library, and the method is the one
/// of the type's own declarations that is written with v8's parameters.
/// </para>
/// <para>
/// Whether a <c>Define</c> method is the v9 one is told from how its parameter's type is written, with the project too:
/// v8 has no <c>PipelineBuilder</c>, so the compiler cannot say.
/// </para>
/// </remarks>
internal sealed class ProcessTaskLifecycle : IMigration
{
    private const string Interface = "Altinn.App.Core.Internal.Process.ProcessTasks.IProcessTask";
    private const string InterfaceType = "IProcessTask";
    private const string BuilderNamespace = "Altinn.App.Core.Features.Process";
    private const string Builder = BuilderNamespace + ".PipelineBuilder";
    private const string BuilderType = "PipelineBuilder";
    private const string Lifecycle = "Lifecycle";

    private static readonly string[] _phases = ["Start", "End", "Abandon"];

    public string Id => "csharp.processTaskLifecycle";
    public string Name => "IProcessTask lifecycle stages";
    public string CleanMessage => "No IProcessTask lifecycle members to update";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var found = new Found(run, files);
            new Compiled(files, found).Find();
            new Written(files, found).Find();
            foreach (var file in files)
            {
                if (found.Changes(file) is { Count: > 0 } changes)
                    file.Replace(Apply(file.Root, changes));
            }
        });
    }

    /// <summary>What becomes of a v8 method: deleted, or replaced by the members given.</summary>
    private sealed record Change(Func<MethodDeclarationSyntax, IEnumerable<MemberDeclarationSyntax>>? Replace);

    /// <summary>
    /// A v8 method of a task and what the decision about it needs to know.
    /// </summary>
    /// <param name="Definitions">The <c>Define</c> methods of the phase in the task, with the v9 builder.</param>
    /// <param name="Collides">Whether the type has another method of the name and parameters of an explicit one.</param>
    /// <param name="Taken">The names of the members of the type.</param>
    /// <param name="Task">The task that implements the interface through the method, when it is not the method's type.</param>
    private sealed record Phase(
        CSharpFile File,
        MethodDeclarationSyntax Method,
        string Name,
        IReadOnlyList<(CSharpFile File, MethodDeclarationSyntax Method)> Definitions,
        bool Collides,
        IReadOnlySet<string> Taken,
        string? Task
    );

    /// <summary>What the run decided, and reports.</summary>
    private sealed class Found
    {
        private readonly MigrationRun _run;
        private readonly Dictionary<CSharpFile, Dictionary<MethodDeclarationSyntax, Change>> _changes = [];
        private readonly HashSet<MethodDeclarationSyntax> _handled = [];
        private readonly HashSet<string> _called;

        public Found(MigrationRun run, IReadOnlyList<CSharpFile> files)
        {
            _run = run;
            Names = CSharpNames.Of(files.Select(file => file.Root));
            // The phases the app calls with two arguments, as it would call a v8 method.
            _called =
            [
                .. files
                    .SelectMany(file => file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                    .Where(call => call.ArgumentList.Arguments.Count == 2)
                    .Select(call => Invoked(call.Expression))
                    .OfType<string>(),
            ];
        }

        public CSharpNames Names { get; }

        public Dictionary<MethodDeclarationSyntax, Change>? Changes(CSharpFile file) =>
            _changes.GetValueOrDefault(file);

        public void Report(Finding finding) => _run.Report(finding);

        /// <summary>Whether the method has not been decided on yet, which it is now.</summary>
        public bool Take(MethodDeclarationSyntax method) => _handled.Add(method);

        /// <summary>
        /// A <c>Define</c> method this migration added, which still throws: the person has not ported the work yet.
        /// </summary>
        public bool Pending(
            IReadOnlyList<(CSharpFile File, MethodDeclarationSyntax Method)> definitions,
            string phase,
            string task
        )
        {
            foreach (var (file, definition) in definitions)
            {
                if (
                    definition.Parent is not TypeDeclarationSyntax type
                    || PortedFrom(type, definition, phase) is not { } method
                )
                    continue;
                if (Take(method))
                    Report(PortToStages(file, method, phase, Private(method), Inherited(type, task), pending: true));
                return true;
            }
            return false;
        }

        public void Decide(Phase phase)
        {
            var (file, method, name) = (phase.File, phase.Method, phase.Name);
            bool isExplicit = method.ExplicitInterfaceSpecifier is not null;
            var member = Member(method);
            if (DoesNothing(method))
            {
                if (isExplicit || !MayBeCalled(method, name))
                {
                    Change(file, method, new Change(null));
                    Report(
                        Finding.Changed(
                            "csharp.rewrite.lifecycle.removeEmpty",
                            $"Removed {member}(string taskId, Instance instance) in {file.Path}. It did nothing, and "
                                + $"v9 {InterfaceType} has no such member.",
                            [Evidence(file, method)]
                        )
                    );
                }
                else
                {
                    Report(
                        Finding.Warning(
                            "csharp.rewrite.lifecycle.keepEmpty",
                            $"{member}(string taskId, Instance instance) in {file.Path} is not part of v9 "
                                + $"{InterfaceType}, and v9 does not call it. It does nothing, so no work is lost. It "
                                + "stays because the app may call or override it. Remove it when nothing does.",
                            [Evidence(file, method)]
                        )
                    );
                }
                return;
            }

            bool composed = phase.Definitions.Any(definition => Composes(definition.Method));
            if (phase.Definitions.Count > 0 && !composed)
            {
                Report(
                    Finding.Manual(
                        "csharp.rewrite.lifecycle.blocked",
                        $"{member}(string taskId, Instance instance) in {file.Path} is not part of v9 {InterfaceType}, "
                            + $"and Define{name}(PipelineBuilder.Lifecycle) of the type cannot take its place: v9 "
                            + "calls only a public void method of that signature, or an explicit implementation. Make "
                            + $"it one, and run the {name} work from it.",
                        [Evidence(file, method)]
                    )
                );
                return;
            }

            string kept = name;
            if (phase.Collides)
            {
                kept = "Run" + name;
                if (phase.Taken.Contains(kept))
                {
                    Report(
                        Finding.Manual(
                            "csharp.rewrite.lifecycle.nameConflict",
                            $"{member}(string taskId, Instance instance) in {file.Path} explicitly implements a member "
                                + $"that v9 {InterfaceType} does not have, beside a method of the same signature, and "
                                + $"the name {kept} is taken too. Fold the two together and compose the work in "
                                + $"Define{name}.",
                            [Evidence(file, method)]
                        )
                    );
                    return;
                }
            }

            if (composed)
            {
                Report(
                    Finding.Warning(
                        "csharp.rewrite.lifecycle.keepMethod",
                        $"{member}(string taskId, Instance instance) in {file.Path} is not part of v9 {InterfaceType}, "
                            + $"and v9 does not call it: the task composes Define{name}, which runs instead."
                            + (isExplicit ? $" It stays as the type's own private {kept}." : ""),
                        [Evidence(file, method)]
                    )
                );
                if (isExplicit)
                    Change(file, method, new Change(current => [MakePrivate(current, kept)]));
                return;
            }

            var builder = BuilderWritten(method, file.Semantics, Names);
            var exception = TypeNames.Written("System.NotImplementedException", method, file.Semantics, Names);
            Change(
                file,
                method,
                new Change(current =>
                    [isExplicit ? MakePrivate(current, kept) : current, Stub(current, name, kept, builder, exception)]
                )
            );
            Report(PortToStages(file, method, name, isExplicit ? kept : null, phase.Task, pending: false));
        }

        // Whether a written type is the v9 builder of a lifecycle phase, PipelineBuilder.Lifecycle.
        public bool IsBuilder(TypeSyntax? type) =>
            type switch
            {
                NullableTypeSyntax nullable => IsBuilder(nullable.ElementType),
                QualifiedNameSyntax { Right.Identifier.Text: Lifecycle } qualified => qualified.Left.ToString()
                    == "global::" + Builder
                    || Names.Refers(qualified.Left, Builder),
                _ => false,
            };

        private void Change(CSharpFile file, MethodDeclarationSyntax method, Change change)
        {
            if (!_changes.TryGetValue(file, out var changes))
                _changes[file] = changes = [];
            changes[method] = change;
        }

        private bool MayBeCalled(MethodDeclarationSyntax method, string phase) =>
            method.Modifiers.Any(SyntaxKind.VirtualKeyword)
            || method.Modifiers.Any(SyntaxKind.OverrideKeyword)
            || _called.Contains(phase);

        private static string? Private(MethodDeclarationSyntax method) =>
            method.Modifiers.Any(SyntaxKind.PrivateKeyword) ? method.Identifier.Text : null;

        private static string? Inherited(TypeDeclarationSyntax type, string task) =>
            type.Identifier.Text == task ? null : task;

        // The v8 method that a Define method this migration added asks to port, as its exception says. Another throw does
        // not make a Define method one of these.
        private static MethodDeclarationSyntax? PortedFrom(
            TypeDeclarationSyntax type,
            MethodDeclarationSyntax definition,
            string phase
        )
        {
            if (
                !Composes(definition)
                || definition.Body?.Statements
                    is not [.., ThrowStatementSyntax { Expression: ObjectCreationExpressionSyntax thrown }]
                || Simple(thrown.Type) != nameof(NotImplementedException)
                || thrown.ArgumentList?.Arguments is not [{ Expression: LiteralExpressionSyntax message }]
            )
                return null;
            return type
                .Members.OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(method =>
                    method.Identifier.Text is var name
                    && (name == phase || name == "Run" + phase)
                    && method.ParameterList.Parameters.Count == 2
                    && Instruction(phase, name) == message.Token.ValueText
                );
        }

        // Whether the method has no effect: it returns or awaits Task.CompletedTask, or is an empty async method.
        private static bool DoesNothing(MethodDeclarationSyntax method)
        {
            if (method.ExpressionBody is { } arrow)
                return IsCompletedTask(arrow.Expression);
            bool isAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);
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
            expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "CompletedTask" } access
            && Invoked(access.Expression) == "Task";

        private static Finding PortToStages(
            CSharpFile file,
            MethodDeclarationSyntax method,
            string phase,
            string? kept,
            string? task,
            bool pending
        )
        {
            var member = method.Parent is TypeDeclarationSyntax type ? $"{type.Identifier.Text}.{phase}" : phase;
            return Finding.Manual(
                "csharp.rewrite.lifecycle.portToStages",
                $"{member}(string taskId, Instance instance) in {file.Path} is not part of v9 {InterfaceType}, and "
                    + "v9 does not call it."
                    + (task is not null ? $" {task} implements {InterfaceType} through it." : "")
                    + (
                        pending
                            ? $" Define{phase} still throws. Port the work to stages and remove what throws. "
                            : $" Added a Define{phase} that stops the build until the work is ported to stages. "
                    )
                    + "Its comment says how: one stage per call to another service, instance data read and changed "
                    + "through context.InstanceDataMutator, and every stage safe to retry."
                    + (kept is not null ? $" The v8 code stays as the type's own private {kept} to port from." : ""),
                [new Evidence(file.Path, Line(method), member)]
            );
        }

        // The explicit implementation as the type's own private method. Its leading trivia, a doc comment too, moves to the
        // modifier.
        private static MethodDeclarationSyntax MakePrivate(MethodDeclarationSyntax method, string name) =>
            method
                .WithExplicitInterfaceSpecifier(null)
                .WithReturnType(method.ReturnType.WithoutLeadingTrivia())
                .WithModifiers(
                    SyntaxFactory.TokenList(
                        SyntaxFactory
                            .Token(SyntaxKind.PrivateKeyword)
                            .WithLeadingTrivia(method.GetLeadingTrivia())
                            .WithTrailingTrivia(SyntaxFactory.Space)
                    )
                )
                .WithIdentifier(SyntaxFactory.Identifier(name).WithTriviaFrom(method.Identifier));

        // Whether v9 calls the Define method: a public void instance method, or an explicit implementation.
        private static bool Composes(MethodDeclarationSyntax definition) =>
            definition.ExplicitInterfaceSpecifier is { } specifier
                ? Simple(specifier.Name) == InterfaceType
                : definition.Modifiers.Any(SyntaxKind.PublicKeyword)
                    && !definition.Modifiers.Any(SyntaxKind.StaticKeyword)
                    && definition.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword };

        private static string? Invoked(ExpressionSyntax expression) =>
            expression switch
            {
                SimpleNameSyntax name => name.Identifier.Text,
                MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
                MemberBindingExpressionSyntax binding => binding.Name.Identifier.Text,
                _ => null,
            };

        private static Evidence Evidence(CSharpFile file, MethodDeclarationSyntax method) =>
            new(file.Path, Line(method), Member(method));

        private static string Member(MethodDeclarationSyntax method) =>
            method.Parent is TypeDeclarationSyntax type
                ? $"{type.Identifier.Text}.{method.Identifier.Text}"
                : method.Identifier.Text;
    }

    /// <summary>What the compiler says, in the files the project compiles.</summary>
    private sealed class Compiled
    {
        private readonly Found _found;
        private readonly Dictionary<SyntaxTree, CSharpFile> _byTree = [];

        public Compiled(IReadOnlyList<CSharpFile> files, Found found)
        {
            _found = found;
            foreach (var file in files)
            {
                if (file.Semantics is not null)
                    _byTree[file.Root.SyntaxTree] = file;
            }
        }

        public void Find()
        {
            var tasks = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var file in _byTree.Values)
            {
                foreach (var declaration in file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                {
                    if (
                        file.Semantics?.GetDeclaredSymbol(declaration) is { } task
                        && task.AllInterfaces.FirstOrDefault(IsInterface) is { } contract
                        && tasks.Add(task)
                    )
                    {
                        foreach (var phase in _phases)
                            Find(task, contract, phase);
                    }
                }
            }
        }

        private void Find(INamedTypeSymbol task, INamedTypeSymbol contract, string phase)
        {
            var definitions = Definitions(task, phase);
            if (_found.Pending(definitions, phase, task.Name))
                return;
            if (
                contract.GetMembers(phase).OfType<IMethodSymbol>().FirstOrDefault(m => m.Parameters.Length == 2)
                    is not { } member
                || task.FindImplementationForInterfaceMember(member) is not IMethodSymbol implementation
                || implementation.ContainingType.TypeKind == TypeKind.Interface
            )
                return;

            if (Declaration(implementation) is not var (declaring, method))
            {
                _found.Report(
                    Finding.Manual(
                        "csharp.rewrite.lifecycle.external",
                        $"{task.Name} implements {InterfaceType}.{phase} through "
                            + $"{implementation.ContainingType.Name}.{phase}, which is not in the code of the app. v9 "
                            + $"has no such member. Give {task.Name} a Define{phase} that runs that work as stages."
                    )
                );
                return;
            }
            if (!_found.Take(method))
                return;

            var type = implementation.ContainingType;
            _found.Decide(
                new Phase(
                    declaring,
                    method,
                    phase,
                    definitions,
                    method.ExplicitInterfaceSpecifier is not null
                        && type.GetMembers(phase)
                            .OfType<IMethodSymbol>()
                            .Any(other =>
                                !other.Equals(implementation, SymbolEqualityComparer.Default)
                                && SameParameters(other, implementation)
                            ),
                    type.GetMembers().Select(other => other.Name).ToHashSet(StringComparer.Ordinal),
                    SymbolEqualityComparer.Default.Equals(type, task) ? null : task.Name
                )
            );
        }

        // The Define methods of the phase with the v9 builder that the task declares or inherits from the app.
        private List<(CSharpFile, MethodDeclarationSyntax)> Definitions(INamedTypeSymbol task, string phase)
        {
            var definitions = new List<(CSharpFile, MethodDeclarationSyntax)>();
            for (var type = task; type is not null; type = type.BaseType)
            {
                foreach (var reference in type.DeclaringSyntaxReferences)
                {
                    if (
                        _byTree.TryGetValue(reference.SyntaxTree, out var file)
                        && reference.GetSyntax() is TypeDeclarationSyntax declaration
                    )
                        definitions.AddRange(
                            DefinitionsIn(declaration, phase, _found).Select(method => (file, method))
                        );
                }
            }
            return definitions;
        }

        private (CSharpFile File, MethodDeclarationSyntax Method)? Declaration(IMethodSymbol method)
        {
            foreach (var reference in method.DeclaringSyntaxReferences)
            {
                if (
                    _byTree.TryGetValue(reference.SyntaxTree, out var file)
                    && reference.GetSyntax() is MethodDeclarationSyntax declaration
                )
                    return (file, declaration);
            }
            return null;
        }

        private static bool IsInterface(INamedTypeSymbol type) =>
            type.ToDisplayString() == Interface && AppLibrary.Declares(type);

        private static bool SameParameters(IMethodSymbol one, IMethodSymbol other) =>
            one.Parameters.Length == other.Parameters.Length
            && one.Parameters.Zip(other.Parameters)
                .All(pair => SymbolEqualityComparer.Default.Equals(pair.First.Type, pair.Second.Type));
    }

    /// <summary>
    /// What the files say that the project does not compile, which is all of them when it could not be loaded. A type
    /// and its other partial declarations are a task when one of them lists the interface.
    /// </summary>
    private sealed class Written(IReadOnlyList<CSharpFile> files, Found found)
    {
        public void Find()
        {
            var all = files
                .Where(file => file.Semantics is null)
                .SelectMany(
                    file => file.Root.DescendantNodes().OfType<TypeDeclarationSyntax>(),
                    (file, type) => (file, type)
                )
                .ToList();
            var types = all.GroupBy(declared => FullName(declared.type), StringComparer.Ordinal);
            foreach (var declarations in types)
            {
                var listed = declarations
                    .SelectMany(declared => declared.type.BaseList?.Types ?? default)
                    .Select(baseType => baseType.Type)
                    .FirstOrDefault(type => Simple(type) == InterfaceType);
                if (listed is null)
                    continue;
                var (file, type) = declarations.First(declared =>
                    declared.type.BaseList?.Types.Any(t => t.Type == listed) == true
                );
                if (found.Names.Declares(InterfaceType) || !found.Names.Refers(listed, Interface))
                {
                    found.Report(
                        Finding.Manual(
                            "csharp.rewrite.lifecycle.ambiguous",
                            $"{type.Identifier.Text} in {file.Path} may implement {InterfaceType} of the app library, "
                                + "which cannot be told without the app's project. If it does, compose its Start, End "
                                + "and Abandon work with DefineStart, DefineEnd and DefineAbandon.",
                            [new Evidence(file.Path, Line(type), type.Identifier.Text)]
                        )
                    );
                    continue;
                }
                var declaredList = declarations.ToList();
                bool inheritedPending =
                    MayInherit(declaredList.Select(declared => declared.type))
                    && ReportInheritedPending(declaredList, all);
                if (
                    !Find(declaredList)
                    && !inheritedPending
                    && MayInherit(declaredList.Select(declared => declared.type))
                )
                {
                    found.Report(
                        Finding.Manual(
                            "csharp.rewrite.lifecycle.mayInherit",
                            $"{type.Identifier.Text} in {file.Path} lists {InterfaceType} but declares none of Start, End "
                                + "and Abandon, so a base class may have them, which cannot be told without the app's "
                                + "project. If one does, give the task a DefineStart, DefineEnd or DefineAbandon that "
                                + "runs that work as stages.",
                            [new Evidence(file.Path, Line(type), type.Identifier.Text)]
                        )
                    );
                }
            }
        }

        // A compiled first run can leave a port stub beside an inherited method on a base class, and its #error then
        // keeps a resumed upgrade from compiling. Report a pending stub on a unique direct base class.
        private bool ReportInheritedPending(
            List<(CSharpFile File, TypeDeclarationSyntax Type)> taskDeclarations,
            List<(CSharpFile File, TypeDeclarationSyntax Type)> all
        )
        {
            var taskName = taskDeclarations[0].Type.Identifier.Text;
            var baseName = taskDeclarations
                .Select(declared => Simple(declared.Type.BaseList?.Types.FirstOrDefault()?.Type))
                .FirstOrDefault(name =>
                    name is not null && !(name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]))
                );
            if (baseName is null)
                return false;
            var bases = all.Where(pair => pair.Type.Identifier.Text == baseName).Take(2).ToList();
            if (
                bases is not [var parent]
                || (parent.Type.BaseList?.Types.Any(t => Simple(t.Type) == InterfaceType) ?? false)
            )
                return false;

            bool any = false;
            foreach (var phase in _phases)
            {
                var definitions = DefinitionsIn(parent.Type, phase, found)
                    .Select(method => (parent.File, method))
                    .ToList();
                if (found.Pending(definitions, phase, taskName))
                    any = true;
            }
            return any;
        }

        // Decides on the methods of each phase in the declarations of a task. Whether it has any.
        private bool Find(List<(CSharpFile File, TypeDeclarationSyntax Type)> declarations)
        {
            bool any = false;
            var methods = declarations
                .SelectMany(
                    declared => declared.Type.Members.OfType<MethodDeclarationSyntax>(),
                    (declared, method) => (declared.File, Method: method)
                )
                .ToList();
            var taken = declarations
                .SelectMany(declared => declared.Type.Members)
                .SelectMany(MemberNames)
                .ToHashSet(StringComparer.Ordinal);
            string task = declarations[0].Type.Identifier.Text;
            foreach (var phase in _phases)
            {
                var definitions = declarations
                    .SelectMany(declared =>
                        DefinitionsIn(declared.Type, phase, found).Select(method => (declared.File, method))
                    )
                    .ToList();
                if (found.Pending(definitions, phase, task))
                {
                    any = true;
                    continue;
                }

                // An explicit implementation is what v8 called, when the type has an implicit one beside it.
                var candidates = methods.Where(pair => IsV8Method(pair.Method, phase)).ToList();
                if (candidates.Count == 0)
                    continue;
                var (declaring, method) = candidates
                    .OrderBy(pair => pair.Method.ExplicitInterfaceSpecifier is null)
                    .First();
                bool collides =
                    method.ExplicitInterfaceSpecifier is not null
                    && methods.Any(pair =>
                        pair.Method != method
                        && pair.Method.ExplicitInterfaceSpecifier is null
                        && pair.Method.Identifier.Text == phase
                    );
                any = true;
                if (found.Take(method))
                    found.Decide(new Phase(declaring, method, phase, definitions, collides, taken, null));
            }
            return any;
        }

        // A method v8 called: an explicit implementation of the interface or a public method, with its parameters.
        private static bool IsV8Method(MethodDeclarationSyntax method, string phase) =>
            method.Identifier.Text == phase
            && method.ParameterList.Parameters is [{ Type: var first }, { Type: var second }]
            && Simple(first) is "string" or "String"
            && Simple(second) == "Instance"
            && (
                method.ExplicitInterfaceSpecifier is { } specifier
                    ? Simple(specifier.Name) == InterfaceType
                    : method.Modifiers.Any(SyntaxKind.PublicKeyword)
            );

        // Whether the first type the task lists is not written as an interface is, so may be a base class.
        private static bool MayInherit(IEnumerable<TypeDeclarationSyntax> declarations) =>
            declarations.Any(type =>
                Simple(type.BaseList?.Types.FirstOrDefault()?.Type) is { } name
                && !(name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]))
            );

        private static IEnumerable<string> MemberNames(MemberDeclarationSyntax member) =>
            member switch
            {
                MethodDeclarationSyntax method => [method.Identifier.Text],
                PropertyDeclarationSyntax property => [property.Identifier.Text],
                EventDeclarationSyntax @event => [@event.Identifier.Text],
                BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable =>
                    variable.Identifier.Text
                ),
                BaseTypeDeclarationSyntax type => [type.Identifier.Text],
                _ => [],
            };

        // The type with the namespaces and types it is in, so that the partial declarations of one type go together.
        private static string FullName(TypeDeclarationSyntax type) =>
            string.Join(
                ".",
                type.AncestorsAndSelf()
                    .Reverse()
                    .Select(node =>
                        node switch
                        {
                            BaseNamespaceDeclarationSyntax ns => ns.Name.ToString(),
                            TypeDeclarationSyntax declared => declared.Identifier.Text + "`" + declared.Arity,
                            _ => null,
                        }
                    )
                    .OfType<string>()
            );
    }

    // The Define methods of a phase that a type declares with the v9 builder, whatever v9 can call of them.
    private static IEnumerable<MethodDeclarationSyntax> DefinitionsIn(
        TypeDeclarationSyntax type,
        string phase,
        Found found
    ) =>
        type
            .Members.OfType<MethodDeclarationSyntax>()
            .Where(method =>
                method.Identifier.Text == "Define" + phase
                && method.ParameterList.Parameters is [{ Type: var builder }]
                && found.IsBuilder(builder)
            );

    private static CompilationUnitSyntax Apply(
        CompilationUnitSyntax root,
        Dictionary<MethodDeclarationSyntax, Change> changes
    )
    {
        var tracked = root.TrackNodes(changes.Keys);
        foreach (var (method, change) in changes)
        {
            if (tracked.GetCurrentNode(method) is not { } current)
                continue;
            tracked = change.Replace is { } replace
                ? tracked.ReplaceNode(current, replace(current))
                : tracked.RemoveNode(current, SyntaxRemoveOptions.KeepDirectives) ?? tracked;
        }
        return tracked;
    }

    private static string? Simple(TypeSyntax? type) =>
        type switch
        {
            SimpleNameSyntax name => name.Identifier.Text,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
            NullableTypeSyntax nullable => Simple(nullable.ElementType),
            PredefinedTypeSyntax predefined => predefined.Keyword.Text,
            _ => null,
        };

    /// <summary>
    /// The <c>Define</c> port stub for a v8 lifecycle method, indented as <paramref name="method"/> is. Shared with
    /// the preview pipeline migration when it updates an earlier studioctl preview's port stub.
    /// </summary>
    internal static MemberDeclarationSyntax Stub(
        MethodDeclarationSyntax method,
        string phase,
        string kept,
        SemanticModel? semantics,
        CSharpNames names
    ) =>
        Stub(
            method,
            phase,
            kept,
            BuilderWritten(method, semantics, names),
            TypeNames.Written("System.NotImplementedException", method, semantics, names)
        );

    private static TypeSyntax BuilderWritten(SyntaxNode at, SemanticModel? semantics, CSharpNames names)
    {
        bool alone =
            names.Imports(at, BuilderNamespace)
            && !names.Declares(BuilderType)
            && (semantics is null || semantics.LookupNamespacesAndTypes(at.SpanStart, name: BuilderType).IsEmpty);
        return SyntaxFactory.ParseTypeName(
            (alone ? "" : "global::" + BuilderNamespace + ".") + BuilderType + "." + Lifecycle
        );
    }

    private static string Instruction(string phase, string method) =>
        $"Port {method} to stages in Define{phase}, then delete the line that throws this exception.";

    // The Define method for a v8 method that does work, after it, indented as it is. The #error stops the build, and
    // the throw keeps the app from starting if only the #error is removed: v9 composes every task's lifecycle when the
    // app starts.
    private static MemberDeclarationSyntax Stub(
        MethodDeclarationSyntax method,
        string phase,
        string kept,
        TypeSyntax builder,
        TypeSyntax exception
    )
    {
        string indent = method
            .GetLeadingTrivia()
            .LastOrDefault(trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia))
            .ToString();
        string newLine = method
            .DescendantTrivia(descendIntoTrivia: false)
            .Concat(method.GetTrailingTrivia())
            .FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            .ToString()
            is { Length: > 0 } found
            ? found
            : "\n";
        string when = phase switch
        {
            "Start" => "when the task starts",
            "End" => "when the task ends",
            _ => "when the task is abandoned",
        };
        string[] lines =
        [
            "",
            $"public void Define{phase}({builder} pipeline)",
            "{",
            $"    #error Port {kept} to stages in Define{phase} as the comment below says, then remove this line.",
            $"    // v9 no longer calls {kept}(string taskId, Instance instance). It runs the stages this method",
            $"    // composes {when}, inside the process transition and before it commits, and saves and",
            $"    // retries each stage on its own. Port the work in {kept} to stages here, then delete {kept}.",
            "    // - Give each call to another service its own stage, so that a retry repeats only the stage that failed.",
            "    // - Read and change instance data through context.InstanceDataMutator, not through IDataClient or",
            "    //   IInstanceClient. The mutator's changes are saved when the stage completes, and later stages see them.",
            "    // - Make each stage safe to run more than once. context.StepId is the same on every retry of a stage and",
            "    //   works as an idempotency key for calls to other services.",
            "    // - Report a failure with StageResult.FailedRetryable or StageResult.FailedPermanent instead of logging",
            "    //   it and carrying on.",
            "    // - The task id is context.InstanceDataMutator.Instance.Process.CurrentTask.ElementId.",
            "    // - Pass each stage as a named method. Its name becomes the step's name in the admin panel.",
            "    //",
            "    // pipeline.Stage(FirstStage).Stage(SecondStage);",
            "    //",
            "    // private async Task<StageResult> FirstStage(StageContext context)",
            "    // {",
            "    //     ...",
            "    //     return StageResult.Completed();",
            "    // }",
            "",
            $"    throw new {exception}(\"{Instruction(phase, kept)}\");",
            "}",
            "",
        ];
        string text = string.Join(newLine, lines.Select(line => line.Length == 0 ? line : indent + line));
        return SyntaxFactory.ParseMemberDeclaration(text)
            ?? throw new InvalidOperationException("The Define method does not parse.");
    }

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
