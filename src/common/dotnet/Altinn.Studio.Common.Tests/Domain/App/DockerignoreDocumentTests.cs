using System.Linq;
using System.Text;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class DockerignoreDocumentTests
{
    private static DockerignoreDocument Document(string text)
    {
        Assert.True(DockerignoreDocument.TryParse(Encoding.UTF8.GetBytes(text), out var document, out var error));
        Assert.Null(error);
        return document;
    }

    [Fact]
    public void ReadsThePatternsWithoutCommentsBlankLinesOrSpaces()
    {
        var document = Document("# ours\r\n.git\n\n  **/bin  \n**/obj\n");

        Assert.Equal([".git", "**/bin", "**/obj"], document.Patterns.Order());
    }

    [Fact]
    public void LeavesOutTheSameWhateverTheOrderAndComments()
    {
        var studios = Document(".git\n**/bin\n");

        Assert.True(Document("# ours\n**/bin\n.git\n").LeavesOutTheSameAs(studios));
        Assert.False(Document(".git\n").LeavesOutTheSameAs(studios));
        Assert.False(Document(".git\n**/bin\nbom.json\n").LeavesOutTheSameAs(studios));
    }

    // A pattern that keeps a file depends on the order of the patterns before it.
    [Fact]
    public void APatternThatKeepsAFileLeavesOutOthers()
    {
        var keeps = Document("**/bin\n!App/bin/keep\n");

        Assert.False(keeps.LeavesOutTheSameAs(keeps));
    }

    [Fact]
    public void RejectsInvalidUtf8()
    {
        Assert.False(DockerignoreDocument.TryParse([0xff], out var document, out var error));
        Assert.Null(document);
        Assert.IsType<AppFileError.NotUtf8>(error);
    }
}
