using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Removes the statements that add the app's subscription key, <c>PlatformSettings.SubscriptionKey</c>, as the
/// <c>Ocp-Apim-Subscription-Key</c> header of a request or of an <c>HttpClient</c>. A v9 app has no subscription key,
/// since the platform proxy adds the app's own to each call to the platform, and v9 has no
/// <c>PlatformSettings.SubscriptionKey</c>.
/// </summary>
/// <remarks>
/// A statement goes only when the compiler says that it is a call of <c>Add</c> or <c>TryAddWithoutValidation</c> of
/// <c>HttpHeaders</c>, that its name is the header's, such as <c>General.SubscriptionKeyHeaderName</c>, and that its
/// value is the app library's <c>PlatformSettings.SubscriptionKey</c>. A key of the app's own, for an API of another
/// owner, stays. So does a statement that is not in a block, that has a comment above it, which may say more about
/// it, or that holds the code of an inactive <c>#if</c> branch, which removing it would lose. Without the project
/// nothing is removed, and every other use of the key is left for
/// <see cref="RemovedApis"/> to report.
/// </remarks>
internal sealed class SubscriptionKeyHeaders : IMigration
{
    private const string Header = "Ocp-Apim-Subscription-Key";
    private const string Key = "SubscriptionKey";
    private const string HttpHeaders = "System.Net.Http.Headers.HttpHeaders";

    public string Id => "csharp.subscriptionKeyHeaders";
    public string Name => "Subscription key headers";
    public string CleanMessage => "No statements that add the app's subscription key to a request";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(code))
            {
                if (file.Semantics is not { } semantics || !CSharpFileIndex.Of(file.Root).HasIdentifier(Key))
                    continue;

                var statements = file
                    .Root.DescendantNodes()
                    .OfType<ExpressionStatementSyntax>()
                    .Where(statement => AddsKey(semantics, statement))
                    .ToList();
                if (statements.Count == 0)
                    continue;

                run.Report(
                    Finding.Changed(
                        "v9.csharp.subscriptionKeyHeaders",
                        $"Removed the statement(s) that add PlatformSettings.SubscriptionKey as the {Header} header in {file.Path}: v9 apps send no subscription key, since the platform proxy adds the app's own to each call to the platform.",
                        [.. statements.Select(statement => CSharpFile.At(file.Path, statement, $"{Header}"))]
                    )
                );
                file.Replace(
                    file.Root.RemoveNodes(statements, SyntaxRemoveOptions.KeepUnbalancedDirectives)
                        ?? throw new InvalidOperationException("The file has nothing left.")
                );
            }
        });
    }

    private static bool AddsKey(SemanticModel semantics, ExpressionStatementSyntax statement)
    {
        if (
            statement.Parent is not BlockSyntax
            || statement
                .GetLeadingTrivia()
                .Any(trivia =>
                    trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
                    || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
                )
            || statement
                .DescendantTrivia(descendIntoTrivia: true)
                .Any(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia))
            || statement.Expression is not InvocationExpressionSyntax call
            || call.ArgumentList.Arguments is not [var name, var value]
            || name.NameColon is not null
            || value.NameColon is not null
            || semantics.GetSymbolInfo(call).Symbol is not IMethodSymbol method
            || method.Name is not ("Add" or "TryAddWithoutValidation")
            || !IsHttpHeaders(method.ContainingType)
        )
            return false;

        return semantics.GetConstantValue(name.Expression) is { HasValue: true, Value: string header }
            && string.Equals(header, Header, StringComparison.OrdinalIgnoreCase)
            && semantics.GetSymbolInfo(value.Expression).Symbol
                is IPropertySymbol { Name: Key, ContainingType.Name: "PlatformSettings" } property
            && AppLibrary.Declares(property);
    }

    private static bool IsHttpHeaders(INamedTypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == HttpHeaders)
                return true;
        }
        return false;
    }
}
