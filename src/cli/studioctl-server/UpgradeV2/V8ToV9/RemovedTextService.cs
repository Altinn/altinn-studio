using Altinn.Studio.Cli.UpgradeV2.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// v9 has no <c>IText</c>. Its one method is <c>IAppResources.GetTexts</c>, which every app has registered, so code
/// that is given an <c>IText</c> is given an <c>IAppResources</c> instead and calls <c>GetTexts</c>. The name
/// <c>GetText</c> was free to keep: <c>IAppResources.GetText</c> reads a file of the app by name.
/// </summary>
/// <remarks>
/// With the project loaded a call is renamed when the compiler says its receiver is <c>IText</c>. Without it a call is
/// renamed only where it is made on a field, property, parameter or local that is declared as an <c>IText</c> in the
/// same type. A call that is missed is made on an <c>IAppResources</c> and gives bytes instead of a task, so it does
/// not compile, while one renamed by mistake could.
/// </remarks>
internal sealed class RemovedTextService : IMigration
{
    private const string TextNamespace = "Altinn.App.Core.Internal.Texts";
    private const string TextType = "IText";
    private const string Text = TextNamespace + "." + TextType;
    private const string TextClient = "Altinn.App.Core.Infrastructure.Clients.Storage.TextClient";
    private const string Resources = "Altinn.App.Core.Internal.App";
    private const string ResourcesType = "IAppResources";

    public string Id => "csharp.textService";
    public string Name => "IText/TextClient";
    public string CleanMessage => "No IText/TextClient usages to migrate";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            var files = run.Open(code);
            var names = CSharpNames.Of(files.Select(file => file.Root));
            foreach (var file in files)
            {
                var root = file.Root;
                // IAppResources has more members than IText. A class that implements IText, and code that names the
                // implementation, is ported by a person, and the file is left whole until then.
                var manual = root.DescendantNodes()
                    .Where(node =>
                        node is BaseTypeSyntax { Type: var type } && names.Refers(type, Text)
                        || IsTypeName(node) && names.Refers(node, TextClient)
                    )
                    .ToList();
                if (manual.Count > 0)
                {
                    run.Report(
                        Finding.Manual(
                            "csharp.rewrite.portTextService",
                            $"{file.Path} implements IText or names TextClient, which v9 removes. Inject IAppResources "
                                + "instead and call GetTexts(org, app, language), then run the upgrade again.",
                            [.. manual.Select(node => new Evidence(file.Path, Line(node), node.ToString()))]
                        )
                    );
                    continue;
                }

                var types = root.DescendantNodes().Where(node => IsTypeName(node) && names.Refers(node, Text)).ToList();
                var calls = root.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Select(call => CalledOnText(call, file.Semantics, names))
                    .OfType<SimpleNameSyntax>()
                    .ToList();
                if (types.Count == 0 && calls.Count == 0)
                    continue;
                var replaced = root.ReplaceSyntax(
                    types,
                    (original, _) => Retyped(original, names),
                    calls.Select(name => name.Identifier),
                    (_, token) => SyntaxFactory.Identifier("GetTexts").WithTriviaFrom(token),
                    [],
                    (_, trivia) => trivia
                );
                if (
                    !names.Declares(ResourcesType)
                    && types.Any(type => type is IdentifierNameSyntax && !names.Imports(type, Resources))
                )
                    replaced = WithUsing(replaced, Resources);
                file.Replace(replaced);
                string message = (types.Count, calls.Count) switch
                {
                    (_, 0) => $"Replaced IText with IAppResources in {file.Path}.",
                    (0, _) => $"Replaced IText.GetText calls with GetTexts in {file.Path}.",
                    _ => $"Replaced IText with IAppResources and its GetText calls with GetTexts in {file.Path}.",
                };
                run.Report(
                    Finding.Changed(
                        "csharp.rewrite.replaceTextService",
                        message,
                        [
                            new Evidence(
                                file.Path,
                                Line(types.Count > 0 ? types[0] : calls[0]),
                                types.Count > 0 ? TextType : "GetText"
                            ),
                        ]
                    )
                );
            }
        });
    }

    // The outermost node of a name of a type, so that a namespace written in front is part of it. A name in a using
    // directive is left: an alias for IText is for a person to change.
    private static bool IsTypeName(SyntaxNode node) =>
        node is IdentifierNameSyntax or QualifiedNameSyntax
        && node.Parent is not QualifiedNameSyntax and not AliasQualifiedNameSyntax and not UsingDirectiveSyntax
        && !(node.Parent is MemberAccessExpressionSyntax access && access.Name == node)
        && node.Ancestors().All(ancestor => ancestor is not UsingDirectiveSyntax);

    private static SyntaxNode Retyped(SyntaxNode original, CSharpNames names)
    {
        if (original is not QualifiedNameSyntax && !names.Declares(ResourcesType))
            return SyntaxFactory.IdentifierName(ResourcesType).WithTriviaFrom(original);
        var global = original.ToString().StartsWith("global::", StringComparison.Ordinal) ? "global::" : "";
        return SyntaxFactory.ParseName($"{global}{Resources}.{ResourcesType}").WithTriviaFrom(original);
    }

    // The name of the method a call makes when it is IText.GetText: by the receiver's type when the project is loaded,
    // or by a declaration of the receiver as IText in the same type or member.
    private static SimpleNameSyntax? CalledOnText(
        InvocationExpressionSyntax call,
        SemanticModel? semantics,
        CSharpNames names
    )
    {
        if (call.ArgumentList.Arguments.Count != 3)
            return null;
        if (
            AppLibrary.Call(call) is not var (receiver, name)
            || name is not IdentifierNameSyntax { Identifier.Text: "GetText" }
        )
            return null;
        if (semantics is not null)
        {
            return
                semantics.GetTypeInfo(receiver).Type is INamedTypeSymbol { Name: TextType } type
                && type.ContainingNamespace.ToDisplayString() == TextNamespace
                && AppLibrary.Declares(type)
                ? name
                : null;
        }
        var declared = receiver switch
        {
            IdentifierNameSyntax identifier => CSharpNames.Declarations(
                identifier,
                identifier.Identifier.Text,
                inMember: true
            ),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax member } =>
                CSharpNames.Declarations(member, member.Identifier.Text, inMember: false),
            _ => [],
        };
        return declared.Count > 0 && declared.All(type => type is not null && names.Refers(type, Text)) ? name : null;
    }

    // Adds a using directive after the others at the top of the file, ended as they are.
    private static CompilationUnitSyntax WithUsing(CompilationUnitSyntax root, string @namespace)
    {
        var endOfLine = root.DescendantTrivia().FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia))
            is { RawKind: not 0 } found
            ? found
            : SyntaxFactory.LineFeed;
        var directive = SyntaxFactory
            .UsingDirective(SyntaxFactory.ParseName(@namespace).WithLeadingTrivia(SyntaxFactory.Space))
            .WithTrailingTrivia(endOfLine);
        if (root.Usings.Count > 0)
            return root.WithUsings(root.Usings.Add(directive));

        var first = root.GetFirstToken(includeZeroWidth: true);
        var withoutHeader = root.ReplaceToken(first, first.WithLeadingTrivia(endOfLine));
        return withoutHeader.WithUsings([directive.WithLeadingTrivia(first.LeadingTrivia)]);
    }

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
