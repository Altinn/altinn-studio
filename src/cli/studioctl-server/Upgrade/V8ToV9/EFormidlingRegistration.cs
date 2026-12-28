using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// v9 registers eFormidling with a builder, <c>services.AddEFormidling().WithMetadata&lt;TM&gt;()</c>, and
/// <c>.WithReceivers&lt;TR&gt;()</c> when the app has receivers of its own. The configuration argument of v8 is gone:
/// v9 binds the <c>EFormidlingClientSettings</c> section of the configuration the app is given.
/// </summary>
/// <remarks>
/// v8 registers its own receivers with <c>AddEFormidlingServices&lt;TM&gt;</c>, and an app names them with
/// <c>AddEFormidlingServices2&lt;TM, DefaultEFormidlingReceivers&gt;</c>. v9 registers them when no other receivers
/// are given, and they are internal to it.
/// </remarks>
internal sealed class EFormidlingRegistration : IMigration
{
    private const string Extensions = "Altinn.App.Core.EFormidling.Extensions";
    private const string ExtensionsType = Extensions + ".ServiceCollectionExtensions";
    private const string DefaultReceivers = "Altinn.App.Core.EFormidling.Implementation.DefaultEFormidlingReceivers";
    private static readonly HashSet<string> _methods = new(StringComparer.Ordinal)
    {
        "AddEFormidlingServices",
        "AddEFormidlingServices2",
    };

    public string Id => "csharp.eFormidlingRegistration";
    public string Name => "eFormidling registration";
    public string CleanMessage => "No v8 eFormidling registration in use";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            var appMethods = files
                .SelectMany(file => file.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                .Where(method => _methods.Contains(method.Identifier.Text))
                .ToList();
            bool globalStaticImport = files.Any(file =>
                file.Root.Usings.Any(directive =>
                    directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && IsStaticExtensionsImport(directive)
                )
            );

            foreach (var file in files)
            {
                var replaced = new Dictionary<InvocationExpressionSyntax, ExpressionSyntax>();
                foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (
                        Registration(call, file.Semantics, names, appMethods, globalStaticImport)
                        is not { } registration
                    )
                        continue;
                    var (method, types) = registration;
                    var evidence = CSharpFile.At(file.Path, call, method.Identifier.Text);
                    if (
                        call.Expression is not MemberAccessExpressionSyntax access
                        || call.ArgumentList.Arguments.Count != 1
                    )
                    {
                        run.Report(
                            Finding.Manual(
                                "csharp.rewrite.registration.unexpectedCall",
                                $"{file.Path} calls {method.Identifier.Text} in a way the upgrade does not change. "
                                    + "Replace it with services.AddEFormidling().WithMetadata<T>().",
                                [evidence]
                            )
                        );
                        continue;
                    }

                    if (types.Count is < 1 or > 2)
                    {
                        run.Report(
                            Finding.Info(
                                "csharp.rewrite.registration.unexpectedArity",
                                $"{file.Path}:{evidence.Line}: left '{method.Identifier.Text}' with {types.Count} type arguments unchanged. "
                                    + "Altinn.App has no such overload, so it is the app's own method.",
                                [evidence]
                            )
                        );
                        continue;
                    }

                    var receivers =
                        types.Count == 2 && !IsDefaultReceivers(types[1], file.Semantics, names) ? types[1] : null;
                    replaced[call] = Builder(call, access, types[0], receivers);
                    run.Report(
                        Finding.Changed(
                            "csharp.rewrite.registration.useBuilder",
                            $"Replaced {method.Identifier.Text} with AddEFormidling().WithMetadata<T>() in {file.Path}. "
                                + "eFormidling reads the EFormidlingClientSettings section of the app's configuration. "
                                + "Use WithConfig(...) for another source.",
                            [evidence]
                        )
                    );
                    if (call.ArgumentList.Arguments[0].Expression is not IdentifierNameSyntax)
                    {
                        run.Report(
                            Finding.Warning(
                                "csharp.rewrite.registration.reviewConfiguration",
                                $"The configuration {file.Path} gave {method.Identifier.Text} was not a plain variable, "
                                    + "and is no longer passed. If eFormidling read its settings from somewhere other "
                                    + "than the app's configuration, pass them with WithConfig(...).",
                                [evidence]
                            )
                        );
                    }
                }

                if (replaced.Count > 0)
                    file.Replace(file.Root.ReplaceNodes(replaced.Keys, (original, _) => replaced[original]));
            }
        });
    }

    // A registration to rewrite or report.
    private static (SimpleNameSyntax Method, SeparatedSyntaxList<TypeSyntax> Types)? Registration(
        InvocationExpressionSyntax call,
        SemanticModel? semantics,
        CSharpNames names,
        List<MethodDeclarationSyntax> appMethods,
        bool globalStaticImport
    )
    {
        var (receiver, method) = call.Expression switch
        {
            MemberAccessExpressionSyntax access => (access.Expression, access.Name),
            MemberBindingExpressionSyntax binding => (null, binding.Name),
            GenericNameSyntax name => (null, name),
            _ => (null, null),
        };
        if (method is not GenericNameSyntax generic || !_methods.Contains(generic.Identifier.Text))
            return null;
        // v8 has no overload with more than two type arguments, even when we cannot resolve the call.
        if (generic.Arity > 2 && receiver is not null && call.ArgumentList.Arguments.Count == 1)
            return (generic, generic.TypeArgumentList.Arguments);
        if (semantics is not null)
        {
            var info = semantics.GetSymbolInfo(call);
            if (info.BoundOrFirstCandidate() is not IMethodSymbol bound)
                return null;
            var target = (bound.ReducedFrom ?? bound).OriginalDefinition;
            bool isLibrary = AppLibrary.Declares(target) && target.ContainingType.ToDisplayString() == ExtensionsType;
            return isLibrary ? (generic, generic.TypeArgumentList.Arguments) : null;
        }
        bool qualified = receiver is not null && names.Refers(receiver, ExtensionsType);
        bool library = qualified || names.Imports(call, Extensions) || ImportsStatically(call, globalStaticImport);
        if (!library)
            return null;
        if (!qualified && CouldBeAppMethod(call, generic.Identifier.Text, appMethods))
            return null;
        return (generic, generic.TypeArgumentList.Arguments);
    }

    private static bool IsDefaultReceivers(TypeSyntax type, SemanticModel? semantics, CSharpNames names) =>
        semantics is not null
            ? semantics.GetTypeInfo(type).Type is { } symbol
                && symbol.ToDisplayString() == DefaultReceivers
                && AppLibrary.Declares(symbol)
            : names.Refers(type, DefaultReceivers);

    private static bool CouldBeAppMethod(
        InvocationExpressionSyntax call,
        string name,
        List<MethodDeclarationSyntax> appMethods
    )
    {
        bool onReceiver = call.Expression is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax;
        int arguments = call.ArgumentList.Arguments.Count;
        return appMethods.Any(method =>
            method.Identifier.Text == name
            && (onReceiver && IsExtension(method) ? Accepts(method, arguments + 1) : Accepts(method, arguments))
        );
    }

    private static bool IsExtension(MethodDeclarationSyntax method) =>
        method.ParameterList.Parameters.Count > 0
        && method.ParameterList.Parameters[0].Modifiers.Any(SyntaxKind.ThisKeyword);

    private static bool Accepts(MethodDeclarationSyntax method, int arguments)
    {
        var parameters = method.ParameterList.Parameters;
        bool hasParams = parameters.Count > 0 && parameters[^1].Modifiers.Any(SyntaxKind.ParamsKeyword);
        int required = parameters.Count(p => p.Default is null && !p.Modifiers.Any(SyntaxKind.ParamsKeyword));
        return arguments >= required && (hasParams || arguments <= parameters.Count);
    }

    private static bool ImportsStatically(SyntaxNode at, bool globalImport) =>
        globalImport || CSharpNames.UsingsInScope(at).Any(IsStaticExtensionsImport);

    private static bool IsStaticExtensionsImport(UsingDirectiveSyntax directive) =>
        directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)
        && directive.Alias is null
        && directive.Name is { } name
        && string.Concat(name.ToString().Where(c => !char.IsWhiteSpace(c)))
            .Replace("global::", "", StringComparison.Ordinal) == ExtensionsType;

    private static ExpressionSyntax Builder(
        InvocationExpressionSyntax call,
        MemberAccessExpressionSyntax access,
        TypeSyntax metadata,
        TypeSyntax? receivers
    )
    {
        ExpressionSyntax builder = SyntaxFactory.InvocationExpression(
            access.WithName(SyntaxFactory.IdentifierName("AddEFormidling").WithTriviaFrom(access.Name)),
            SyntaxFactory.ArgumentList()
        );
        builder = With(builder, "WithMetadata", metadata);
        if (receivers is not null)
            builder = With(builder, "WithReceivers", receivers);
        return builder.WithTrailingTrivia(call.GetTrailingTrivia());
    }

    private static InvocationExpressionSyntax With(ExpressionSyntax builder, string method, TypeSyntax type) =>
        SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                builder,
                SyntaxFactory.GenericName(
                    SyntaxFactory.Identifier(method),
                    SyntaxFactory.TypeArgumentList(SyntaxFactory.SingletonSeparatedList(type.WithoutTrivia()))
                )
            ),
            SyntaxFactory.ArgumentList()
        );
}
