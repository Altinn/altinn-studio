using Altinn.Studio.Designer.Services.Implementation;
using Xunit;

namespace Designer.Tests.Services;

public class GitAttributesTests
{
    private static readonly string[] _export = ["export-ignore", "export-subst"];

    [Theory]
    [InlineData("App/App.csproj export-ignore", "export-ignore")]
    [InlineData("deployment/app.yaml export-subst", "export-subst")]
    [InlineData("*.yaml export-ignore=true", "export-ignore")]
    [InlineData("App/App.csproj\ttext\texport-ignore", "export-ignore")]
    [InlineData("   App/App.csproj   export-ignore   ", "export-ignore")]
    [InlineData("App/App.csproj -text export-ignore eol=lf", "export-ignore")]
    [InlineData("\"App/My Project.csproj\" export-ignore", "export-ignore")]
    [InlineData("\"App/a\\\"b.csproj\" export-ignore", "export-ignore")]
    [InlineData("[attr]hidden export-ignore", "export-ignore")]
    [InlineData("App/App.csproj export-ignore\r", "export-ignore")]
    [InlineData("﻿App/App.csproj export-ignore", "export-ignore")]
    public void Sets_FindsAnAttributeThatIsSet(string content, string attribute)
    {
        Assert.Equal([attribute], GitAttributes.Sets(content, _export));
    }

    [Theory]
    [InlineData("App/App.csproj -export-ignore")]
    [InlineData("App/App.csproj !export-ignore")]
    [InlineData("# App/App.csproj export-ignore")]
    [InlineData("   # App/App.csproj export-ignore")]
    [InlineData("")]
    [InlineData("\n\n")]
    [InlineData("App/App.csproj")]
    [InlineData("export-ignore")]
    [InlineData("\"App/export-ignore export-subst\" text")]
    [InlineData("App/App.csproj export-ignored -export-subst")]
    [InlineData("App/App.csproj text eol=lf binary")]
    public void Sets_FindsNothingWhenNoneIsSet(string content)
    {
        Assert.Empty(GitAttributes.Sets(content, _export));
    }

    [Fact]
    public void Sets_FindsEachAttributeOnceInTheOrderTheyFirstAppear()
    {
        const string Content = """
            # Release files
            deployment/app.yaml export-subst
            App/App.csproj export-ignore

            docs/** export-ignore
            """;

        Assert.Equal(["export-subst", "export-ignore"], GitAttributes.Sets(Content, _export));
    }
}
