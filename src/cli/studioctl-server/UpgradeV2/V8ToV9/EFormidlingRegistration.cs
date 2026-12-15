using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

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
        var code = migration.Edits(FormsAppFiles.Code);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            // A method of the app with the name would be called instead of the library's.
            if (
                files.Any(file =>
                    file.Root.DescendantNodes()
                        .OfType<MethodDeclarationSyntax>()
                        .Any(method => _methods.Contains(method.Identifier.Text))
                )
            )
                return;

            foreach (var file in files)
            {
                var replaced = new Dictionary<InvocationExpressionSyntax, ExpressionSyntax>();
                foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (Registration(call, names) is not { } registration)
                        continue;
                    var (method, types) = registration;
                    var evidence = new Evidence(file.Path, Line(call), method.Identifier.Text);
                    if (
                        call.Expression is not MemberAccessExpressionSyntax access
                        || call.ArgumentList.Arguments.Count != 1
                        || types.Count is < 1 or > 2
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

                    var receivers = types.Count == 2 && !names.Refers(types[1], DefaultReceivers) ? types[1] : null;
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

    // The method and type arguments of a call of the library's v8 registration.
    private static (SimpleNameSyntax Method, SeparatedSyntaxList<TypeSyntax> Types)? Registration(
        InvocationExpressionSyntax call,
        CSharpNames names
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
        bool library =
            names.Imports(call, Extensions)
            || receiver is not null && names.Refers(receiver, Extensions + ".ServiceCollectionExtensions");
        return library ? (generic, generic.TypeArgumentList.Arguments) : null;
    }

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

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
