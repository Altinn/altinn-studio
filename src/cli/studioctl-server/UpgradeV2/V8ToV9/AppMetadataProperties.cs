using Altinn.Studio.Cli.UpgradeV2.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>
/// v9 has the application metadata, the policy and the process of the app in memory, and <c>IAppMetadata</c> gives them
/// as the properties <c>ApplicationMetadata</c>, <c>XacmlPolicy</c> and <c>ProcessDefinition</c>. A call of
/// <c>GetApplicationMetadata()</c>, <c>GetApplicationXACMLPolicy()</c> or <c>GetApplicationBPMNProcess()</c> that is
/// awaited, also after <c>ConfigureAwait(..)</c>, or blocked on with <c>.Result</c>, becomes a read of the property.
/// </summary>
/// <remarks>
/// v9 keeps the methods as obsolete, and they return the property as a task. So a call that is not awaited where it is
/// made, such as one returned as a task, is left and still compiles, and a person is told about it. A method whose
/// only await is rewritten stays <c>async</c>. Apps made from the template do not warn about that (CS1998).
/// </remarks>
internal sealed class AppMetadataProperties : IMigration
{
    private static readonly Dictionary<string, string> _properties = new(StringComparer.Ordinal)
    {
        ["GetApplicationMetadata"] = "ApplicationMetadata",
        ["GetApplicationXACMLPolicy"] = "XacmlPolicy",
        ["GetApplicationBPMNProcess"] = "ProcessDefinition",
    };

    public string Id => "csharp.appMetadataProperties";
    public string Name => "IAppMetadata properties";
    public string CleanMessage => "No IAppMetadata method calls in use";

    public void Define(MigrationBuilder migration)
    {
        var code = migration.Edits(V8Code.Files);
        migration.Runs(run =>
        {
            foreach (var file in run.Open(code))
            {
                var metadata = new ExpressionsOfType(file.Root, file.Semantics, "IAppMetadata");
                var calls = file
                    .Root.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Select(invocation => Call(invocation, metadata))
                    .OfType<MetadataCall>()
                    .ToList();
                if (calls.Count == 0)
                    continue;

                var reads = new Dictionary<SyntaxNode, MetadataCall>();
                foreach (var call in calls)
                {
                    if (Read(call.Invocation) is { } read && !read.Ancestors().Any(reads.ContainsKey))
                        reads[read] = call;
                }
                foreach (var (read, call) in reads)
                    run.Report(Replaced(file.Path, read, call));
                foreach (var call in calls.Where(call => !reads.ContainsValue(call)))
                    run.Report(NotAwaited(file.Path, call));
                if (reads.Count > 0)
                    file.Replace(
                        file.Root.ReplaceNodes(reads.Keys, (original, _) => Property(original, reads[original]))
                    );
            }
        });
    }

    private static MetadataCall? Call(InvocationExpressionSyntax invocation, ExpressionsOfType metadata) =>
        invocation
            is {
                ArgumentList.Arguments.Count: 0,
                Expression: MemberAccessExpressionSyntax { Expression: var receiver, Name: var method }
            }
        && _properties.TryGetValue(method.Identifier.Text, out var property)
        && metadata.Has(receiver)
            ? new MetadataCall(invocation, receiver, method.Identifier.Text, property)
            : null;

    // The expression that gives what the task gives: the await of the call, or the call's Result.
    private static ExpressionSyntax? Read(InvocationExpressionSyntax invocation)
    {
        if (
            invocation.Parent is MemberAccessExpressionSyntax { Name.Identifier.Text: "Result" } result
            && result.Expression == invocation
        )
            return result;

        ExpressionSyntax awaited = invocation;
        while (true)
        {
            switch (awaited.Parent)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    awaited = parenthesized;
                    continue;
                case MemberAccessExpressionSyntax { Name.Identifier.Text: "ConfigureAwait" } access
                    when access.Expression == awaited
                        && access.Parent is InvocationExpressionSyntax configured
                        && configured.Expression == access:
                    awaited = configured;
                    continue;
                case AwaitExpressionSyntax awaiting:
                    return awaiting;
                default:
                    return null;
            }
        }
    }

    private static ExpressionSyntax Property(SyntaxNode read, MetadataCall call) =>
        SyntaxFactory
            .MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                call.Receiver.WithoutTrivia(),
                SyntaxFactory.IdentifierName(call.Replacement)
            )
            .WithTriviaFrom(read);

    private static Finding Replaced(AppPath path, SyntaxNode read, MetadataCall call) =>
        Finding.Changed(
            "csharp.rewrite.readMetadataProperties",
            $"Replaced {read.WithoutTrivia()} with {call.Receiver.WithoutTrivia()}.{call.Replacement} in {path}, since v9 "
                + "has the file in memory. A method that awaited nothing else still compiles. Remove its async when "
                + "you next change it.",
            [new Evidence(path, Line(read), call.Method)]
        );

    private static Finding NotAwaited(AppPath path, MetadataCall call) =>
        Finding.Warning(
            "csharp.rewrite.reviewUnawaitedMetadata",
            $"{path} calls {call.Receiver.WithoutTrivia()}.{call.Method}() without awaiting it where it is made, so it "
                + $"was left. It still works in v9, and is obsolete. Read the property {call.Replacement} instead when "
                + "you next change it.",
            [new Evidence(path, Line(call.Invocation), call.Method)]
        );

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private sealed record MetadataCall(
        InvocationExpressionSyntax Invocation,
        ExpressionSyntax Receiver,
        string Method,
        string Replacement
    );
}
