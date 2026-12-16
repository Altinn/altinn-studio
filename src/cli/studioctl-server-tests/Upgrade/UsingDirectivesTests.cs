using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Studioctl.Tests.Upgrade;

public sealed class UsingDirectivesTests
{
    [Theory]
    [InlineData(
        "using Altinn.App.Core.Features.Auth;\nusing Altinn.App.Core.Internal.Data;\n",
        "using Altinn.App.Core.Features.Auth;\nusing Altinn.App.Core.Features.Process;\nusing Altinn.App.Core.Internal.Data;\n"
    )]
    [InlineData(
        "using System.Text;\nusing Altinn.App.Core.Features.Auth;\nusing Altinn.App.Core.Internal.Data;\n",
        "using System.Text;\nusing Altinn.App.Core.Features.Auth;\nusing Altinn.App.Core.Features.Process;\nusing Altinn.App.Core.Internal.Data;\n"
    )]
    [InlineData(
        "using Altinn.App.Core.Internal.Data;\nusing Altinn.App.Core.Features.Auth;\n",
        "using Altinn.App.Core.Internal.Data;\nusing Altinn.App.Core.Features.Auth;\nusing Altinn.App.Core.Features.Process;\n"
    )]
    [InlineData(
        "using Altinn.App.Core.Features.Auth;\nusing static System.Math;\n",
        "using Altinn.App.Core.Features.Auth;\nusing Altinn.App.Core.Features.Process;\nusing static System.Math;\n"
    )]
    [InlineData(
        "// The header.\nusing Microsoft.Extensions.Logging;\n",
        "// The header.\nusing Altinn.App.Core.Features.Process;\nusing Microsoft.Extensions.Logging;\n"
    )]
    [InlineData("namespace App;\n", "using Altinn.App.Core.Features.Process;\nnamespace App;\n")]
    public void AUsingGoesInOrderWhenTheFileHasItsUsingsInOrder(string before, string after)
    {
        var root = (CompilationUnitSyntax)
            CSharpSyntaxTree
                .ParseText(before, cancellationToken: TestContext.Current.CancellationToken)
                .GetRoot(TestContext.Current.CancellationToken);

        var added = UsingDirectives.Add(root, "Altinn.App.Core.Features.Process");

        Assert.Equal(after, added.ToFullString());
    }
}
