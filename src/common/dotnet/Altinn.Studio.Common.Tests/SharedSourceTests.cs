using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Altinn.Studio.Common.Tests;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed class SharedSourceTests
{
    /// <summary>
    /// Another assembly may compile these files into itself, where a public type would become part of its public
    /// API. This parses each file as such an assembly does, without <c>ALTINN_STUDIO_COMMON_PUBLIC</c>.
    /// </summary>
    [Theory]
    [InlineData("")] // netstandard2.0, as in the App backend's analyzers
    [InlineData("NET8_0_OR_GREATER")] // as in the app library
    public void NoTopLevelType_IsPublicInAnotherAssembly(string symbols)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "CommonSources");
        string[] files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        CSharpParseOptions options = CSharpParseOptions.Default.WithPreprocessorSymbols(
            symbols.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        );

        var publicTypes = new List<string>();
        foreach (string file in files)
        {
            SyntaxNode unit = CSharpSyntaxTree
                .ParseText(File.ReadAllText(file), options, cancellationToken: TestContext.Current.CancellationToken)
                .GetRoot(TestContext.Current.CancellationToken);
            IEnumerable<MemberDeclarationSyntax> topLevelTypes = unit.DescendantNodes(node =>
                    node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax
                )
                .OfType<MemberDeclarationSyntax>()
                .Where(member => member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);
            foreach (MemberDeclarationSyntax type in topLevelTypes)
            {
                if (type.Modifiers.Any(SyntaxKind.PublicKeyword))
                {
                    int line =
                        type.Modifiers.First(m => m.IsKind(SyntaxKind.PublicKeyword))
                            .GetLocation()
                            .GetLineSpan()
                            .StartLinePosition.Line + 1;
                    publicTypes.Add($"{Path.GetRelativePath(root, file)}:{line}");
                }
            }
        }

        Assert.Empty(publicTypes);
    }
}
