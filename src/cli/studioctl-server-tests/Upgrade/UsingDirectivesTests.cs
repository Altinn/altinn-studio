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
    [InlineData("namespace App;\n", "using Altinn.App.Core.Features.Process;\n\nnamespace App;\n")]
    [InlineData(
        "#define TRACE\n// The header.\nnamespace App;\n",
        "#define TRACE\n// The header.\nusing Altinn.App.Core.Features.Process;\n\nnamespace App;\n"
    )]
    public void AUsingGoesInOrderWhenTheFileHasItsUsingsInOrder(string before, string after)
    {
        var root = (CompilationUnitSyntax)
            CSharpSyntaxTree
                .ParseText(before, cancellationToken: TestContext.Current.CancellationToken)
                .GetRoot(TestContext.Current.CancellationToken);

        var added = UsingDirectives.Add(root, "Altinn.App.Core.Features.Process");

        Assert.Equal(after, added.ToFullString());
    }

    [Theory]
    // In order as an IDE sorts them, part by part and ignoring case.
    [InlineData(
        "using Altinn.App.Core.Features;\nusing Altinn.App.logic;\nusing Altinn.App.Models;\n",
        "Altinn.App.Core.Internal.Data",
        "using Altinn.App.Core.Features;\nusing Altinn.App.Core.Internal.Data;\nusing Altinn.App.logic;\nusing Altinn.App.Models;\n"
    )]
    // The System namespaces are not quite in order, so it goes after the one with the most of its namespace.
    [InlineData(
        "using System;\nusing System.Threading.Tasks;\nusing System.Collections.Generic;\nusing Altinn.App.Core.Features;\nusing Altinn.App.Core.Internal.App;\nusing Altinn.Platform.Storage.Interface.Models;\n",
        "Altinn.App.Core.Features.Process",
        "using System;\nusing System.Threading.Tasks;\nusing System.Collections.Generic;\nusing Altinn.App.Core.Features;\nusing Altinn.App.Core.Features.Process;\nusing Altinn.App.Core.Internal.App;\nusing Altinn.Platform.Storage.Interface.Models;\n"
    )]
    [InlineData(
        "using System;\nusing System.Threading.Tasks;\nusing System.Collections.Generic;\nusing Altinn.App.Core.Internal.App;\nusing Altinn.App.Core.Internal.Data;\nusing Altinn.App.Models;\n",
        "Altinn.App.Core.Features.Process",
        "using System;\nusing System.Threading.Tasks;\nusing System.Collections.Generic;\nusing Altinn.App.Core.Features.Process;\nusing Altinn.App.Core.Internal.App;\nusing Altinn.App.Core.Internal.Data;\nusing Altinn.App.Models;\n"
    )]
    // Groups apart: it goes into the group that shares the most of its namespace, below the blank line.
    [InlineData(
        "using System.IO;\n\nusing Altinn.App.Models;\n",
        "Altinn.App.Core.Features",
        "using System.IO;\n\nusing Altinn.App.Core.Features;\nusing Altinn.App.Models;\n"
    )]
    [InlineData(
        "using System.IO;\n\nusing Altinn.App.Models;\n",
        "System.Text",
        "using System.IO;\nusing System.Text;\n\nusing Altinn.App.Models;\n"
    )]
    [InlineData(
        "using Altinn.App.Core.Features;\nusing System.IO;\n",
        "Altinn.App.Core.Features",
        "using Altinn.App.Core.Features;\nusing System.IO;\n"
    )]
    public void AUsingGoesWhereAPersonWouldPutIt(string before, string ns, string after)
    {
        var root = (CompilationUnitSyntax)
            CSharpSyntaxTree
                .ParseText(before, cancellationToken: TestContext.Current.CancellationToken)
                .GetRoot(TestContext.Current.CancellationToken);

        var added = UsingDirectives.Add(root, ns);

        Assert.Equal(after, added.ToFullString());
    }
}
