using System.Collections.Generic;
using Altinn.Studio.Designer.Services.Implementation;
using Xunit;

namespace Designer.Tests.Services;

public class GitAttributesTests
{
    private static readonly string[] _export = ["export-ignore", "export-subst"];

    [Theory]
    [InlineData("App/App.csproj export-ignore", "export-ignore")]
    [InlineData("deployment/app.yaml export-subst", "export-subst")]
    [InlineData("App/App.csproj\ttext\texport-ignore", "export-ignore")]
    [InlineData("   App/App.csproj   export-ignore   ", "export-ignore")]
    [InlineData("App/App.csproj -text export-ignore eol=lf", "export-ignore")]
    [InlineData("\"App/My Project.csproj\" export-ignore", "export-ignore")]
    [InlineData("\"App/a\\\"b.csproj\" export-ignore", "export-ignore")]
    [InlineData("[attr]hidden export-ignore\nApp/App.csproj hidden", "export-ignore")]
    [InlineData("[attr]outer hidden\n[attr]hidden export-subst\n*.yaml outer", "export-subst")]
    [InlineData("App/App.csproj export-ignore\r", "export-ignore")]
    [InlineData("README.md -export-ignore export-ignore", "export-ignore")]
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
    // As git archive reads them, checked against it: a value is not set, a macro sets nothing until a line uses it,
    // and git discards a line with a name it does not allow and one whose pattern starts with !.
    [InlineData("*.yaml export-ignore=true")]
    [InlineData("[attr]hidden export-ignore")]
    [InlineData("[attr]hidden export-ignore\nApp/App.csproj hidden=1")]
    [InlineData("App/App.csproj export-ignore # release notes")]
    [InlineData("!App/App.csproj export-ignore")]
    [InlineData("README.md export-ignore -export-ignore")]
    [InlineData("README.md export-ignore !export-ignore")]
    [InlineData("README.md export-ignore export-ignore=1")]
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

    [Fact]
    public void Sets_UsesTheMacrosOfTheRootFileInEveryFile()
    {
        List<(string File, string Attribute)> found = GitAttributes.Sets(
            [(".gitattributes", "[attr]hidden export-ignore"), ("App/.gitattributes", "App.csproj hidden")],
            _export
        );

        Assert.Equal([("App/.gitattributes", "export-ignore")], found);
    }

    [Fact]
    public void Sets_IgnoresAMacroDefinedBelowTheRoot()
    {
        Assert.Empty(
            GitAttributes.Sets([("App/.gitattributes", "[attr]hidden export-ignore\nApp.csproj hidden")], _export)
        );
    }
}
