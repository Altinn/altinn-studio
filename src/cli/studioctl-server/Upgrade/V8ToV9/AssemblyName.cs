using Altinn.Studio.Cli.Upgrade.Forms;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// Renames the app's assembly from <c>Altinn.App</c> to <c>Altinn.Application</c>, the name the template has had
/// since v8, so that the app starts the way Studio's default Dockerfile starts it. Dockerfiles, VS Code launch
/// configurations and C# code that name the assembly follow.
/// </summary>
internal sealed class AssemblyName : IMigration
{
    internal const string OldName = "Altinn.App";
    internal const string NewName = "Altinn.Application";

    private const string OldDll = OldName + ".dll";
    private const string NewDll = NewName + ".dll";

    public string Id => "project.assemblyName";
    public string Name => "Assembly name";
    public string CleanMessage => $"The assembly is not named {OldName}";

    public void Define(MigrationBuilder migration)
    {
        var project = migration.Edits(FormsAppFiles.Project);
        var dockerfile = migration.Edits(FormsAppFiles.Dockerfile);
        var appDockerfile = migration.Edits(FormsAppFiles.AppDockerfile);
        var vsCodeLaunch = migration.Edits(FormsAppFiles.VsCodeLaunch);
        var appVsCodeLaunch = migration.Edits(FormsAppFiles.AppVsCodeLaunch);
        var allCode = migration.Edits(FormsAppFiles.AllCode);
        migration.Runs(run =>
        {
            if (run.Open(project) is not { } projectFile)
                return;

            if (!new ProjectFileWriter(projectFile.Edit).ReplacePropertyValue("AssemblyName", OldName, NewName))
                return;

            void Report(AppPath path) =>
                run.Report(
                    Finding.Changed(
                        "project.assemblyLaunchFile",
                        $"{path} starts {NewDll}.",
                        [new Evidence(path, Symbol: OldDll)]
                    )
                );
            foreach (var input in new[] { dockerfile, appDockerfile })
            {
                if (run.Open(input) is { } file && new DockerfileWriter(file.Edit).ReplaceFileReference(OldDll, NewDll))
                    Report(file.Path);
            }
            foreach (var input in new[] { vsCodeLaunch, appVsCodeLaunch })
            {
                if (
                    run.Open(input) is { } file
                    && new VsCodeLaunchWriter(file.Edit).ReplaceFileReference(OldDll, NewDll)
                )
                    Report(file.Path);
            }

            foreach (var codeFile in run.Open(allCode))
            {
                if (IsBuildOutput(codeFile.Path))
                    continue;
                RenameInCode(codeFile, run);
            }

            run.Report(
                Finding.Changed(
                    "project.assemblyRenamed",
                    $"Assembly renamed from {OldName} to {NewName}, as in the template.",
                    [new Evidence(projectFile.Path, Symbol: "AssemblyName")]
                )
            );
        });
    }

    private static void RenameInCode(CSharpFile file, MigrationRun run)
    {
        var rewriter = new AssemblyReferenceRewriter();
        var updated = (CompilationUnitSyntax)rewriter.Visit(file.Root);
        if (rewriter.ChangedLines.Count == 0)
            return;

        file.Replace(updated);
        foreach (var line in rewriter.ChangedLines)
        {
            run.Report(
                Finding.Changed(
                    "project.assemblyUsages",
                    $"{file.Path}:{line} names the assembly {NewName}.",
                    [new Evidence(file.Path, line, OldName)]
                )
            );
        }
    }

    private static bool IsBuildOutput(AppPath path)
    {
        var segments = path.Value.Split('/');
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (
                string.Equals(segments[i], "bin", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segments[i], "obj", StringComparison.OrdinalIgnoreCase)
            )
                return true;
        }

        return false;
    }

    // Rewrites the two forms in C# that always name the assembly and never the namespace:
    // 1. Assembly-qualified type names ending with ", Altinn.App" or ",Altinn.App" at the end of a string literal.
    // 2. Assembly.Load("Altinn.App") or Assembly.Load(@"Altinn.App").
    private sealed class AssemblyReferenceRewriter : CSharpSyntaxRewriter
    {
        public List<int> ChangedLines { get; } = [];

        public override SyntaxNode? VisitLiteralExpression(LiteralExpressionSyntax node)
        {
            if (!node.IsKind(SyntaxKind.StringLiteralExpression))
                return base.VisitLiteralExpression(node);

            var token = node.Token;
            var raw = token.Text;
            var value = token.ValueText;
            if (EndsWithAssemblyQualifier(raw, value))
            {
                return ReplaceStringToken(node, token, raw, value);
            }

            if (
                string.Equals(value, OldName, StringComparison.Ordinal)
                && raw.EndsWith(OldName + "\"", StringComparison.Ordinal)
                && IsAssemblyLoadArgument(node)
            )
            {
                return ReplaceStringToken(node, token, raw, value);
            }

            return base.VisitLiteralExpression(node);
        }

        public override SyntaxNode? VisitInterpolatedStringExpression(InterpolatedStringExpressionSyntax node)
        {
            var visited = (InterpolatedStringExpressionSyntax?)base.VisitInterpolatedStringExpression(node);
            if (visited is null || visited.Contents.Count == 0)
                return visited;

            if (visited.Contents[^1] is not InterpolatedStringTextSyntax last)
                return visited;

            var token = last.TextToken;
            if (!EndsWithAssemblyQualifierText(token.Text) || !EndsWithAssemblyQualifierText(token.ValueText))
                return visited;

            var originalLast = (InterpolatedStringTextSyntax)node.Contents[^1];
            ChangedLines.Add(CSharpFile.Line(originalLast.TextToken));

            var newText = token.Text[..^OldName.Length] + NewName;
            var newValue = token.ValueText[..^OldName.Length] + NewName;
            var newToken = SyntaxFactory.Token(
                token.LeadingTrivia,
                SyntaxKind.InterpolatedStringTextToken,
                newText,
                newValue,
                token.TrailingTrivia
            );
            var contents = visited.Contents.Replace(last, last.WithTextToken(newToken));
            return visited.WithContents(contents);
        }

        private LiteralExpressionSyntax ReplaceStringToken(
            LiteralExpressionSyntax node,
            SyntaxToken token,
            string raw,
            string value
        )
        {
            ChangedLines.Add(CSharpFile.Line(token));
            var newRaw = raw[..^(OldName.Length + 1)] + NewName + "\"";
            var newValue = value[..^OldName.Length] + NewName;
            var newToken = SyntaxFactory.Literal(token.LeadingTrivia, newRaw, newValue, token.TrailingTrivia);
            return node.WithToken(newToken);
        }

        private static bool EndsWithAssemblyQualifier(string raw, string value) =>
            raw.EndsWith(OldName + "\"", StringComparison.Ordinal)
            && EndsWithAssemblyQualifierText(value)
            && EndsWithAssemblyQualifierText(raw[..^1]);

        private static bool EndsWithAssemblyQualifierText(string text)
        {
            if (!text.EndsWith(OldName, StringComparison.Ordinal))
                return false;

            var i = text.Length - OldName.Length - 1;
            while (i >= 0 && text[i] is ' ' or '\t')
                i--;

            return i >= 0 && text[i] == ',';
        }

        private static bool IsAssemblyLoadArgument(LiteralExpressionSyntax node) =>
            node.Parent is ArgumentSyntax argument
            && argument.Parent is ArgumentListSyntax list
            && list.Arguments.Count > 0
            && ReferenceEquals(list.Arguments[0], argument)
            && list.Parent
                is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Load" } member,
                }
            && member.Expression
                is IdentifierNameSyntax { Identifier.Text: "Assembly" }
                    or MemberAccessExpressionSyntax { Name.Identifier.Text: "Assembly" };
    }
}
