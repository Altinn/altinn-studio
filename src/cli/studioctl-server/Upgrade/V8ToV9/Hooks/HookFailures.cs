using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9.Hooks;

internal static class HookFailures
{
    public static void Report(
        Changes changes,
        CSharpFile file,
        MethodDeclarationSyntax declaration,
        string site,
        Func<SyntaxNode, bool> afterWrite
    )
    {
        foreach (
            var thrown in declaration
                .DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .Where(n => n is ThrowStatementSyntax or ThrowExpressionSyntax)
        )
        {
            var exception = RemovableHook.Unwrap((file.Semantics?.GetOperation(thrown) as IThrowOperation)?.Exception);
            if (
                exception?.Type?.ToDisplayString() == "System.UnauthorizedAccessException"
                || exception is IObjectCreationOperation creation
                    && AppLibrary.Declares(creation.Type)
                    && creation.Type?.ToDisplayString() == "Altinn.App.Core.Helpers.ServiceException"
                    && creation.Arguments.Any(a =>
                        a.Parameter?.Ordinal == 0 && a.Value.ConstantValue.Value is 401 or 403
                    )
            )
                changes.Report(
                    file,
                    thrown,
                    FindingKind.Manual,
                    $"{site} In v9 this fails the workflow step and may trigger retries. To reject the request before the workflow starts, "
                        + "move access checks to IUserActionAuthorizer or an authorization policy and business validation to a task validator."
                );
            else if (afterWrite(thrown))
                changes.Report(
                    file,
                    thrown,
                    FindingKind.Manual,
                    $"{site} v9 discards the earlier write when the step fails, even with FailedPermanent. "
                        + "Save corrections in a successful write before submission. "
                        + "Use a task validator to reject invalid input before the transition is accepted."
                );
            else
                changes.Report(
                    file,
                    thrown,
                    FindingKind.Warning,
                    $"{site} If the exception escapes, v9 discards the step's pending changes and may retry it. "
                        + "Use a task validator to reject invalid input before the transition is accepted. "
                        + "Reserve HandlerResult.FailedPermanent(message) for permanent technical failures."
                );
        }
    }
}
