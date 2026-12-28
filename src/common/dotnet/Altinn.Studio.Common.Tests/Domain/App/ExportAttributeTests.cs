using System.Linq;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

// A .gitattributes that names export-ignore or export-subst refuses a release, since git archive changes what the
// release is read from. The rule finds more than git acts on, and never less.
public sealed class ExportAttributeTests
{
    [Theory]
    [InlineData("App/App.csproj export-ignore", "export-ignore")]
    [InlineData("*.yaml export-subst", "export-subst")]
    [InlineData("App/App.csproj export-ignore=true", "export-ignore")]
    [InlineData("  \tApp/App.csproj\texport-ignore\r", "export-ignore")]
    [InlineData("App/App.csproj text export-ignore export-subst", "export-ignore,export-subst")]
    // Git does not act on these, but they are found, as intended.
    [InlineData("App/App.csproj -export-ignore", "export-ignore")]
    [InlineData("App/App.csproj !export-subst", "export-subst")]
    [InlineData("README.md export-ignore -export-ignore", "export-ignore")]
    [InlineData("[attr]hidden export-ignore", "export-ignore")]
    public void Build_FindsAnExportAttributeInAnyForm(string content, string expected)
    {
        AppDescription app = TestAppSource.Describe((".gitattributes", content));

        Assert.Equal(expected.Split(','), app.ExportAttributes.Select(use => use.Name));
        Assert.All(app.ExportAttributes, use => Assert.Equal(".gitattributes", use.File.Value));
    }

    [Theory]
    [InlineData("# App/App.csproj export-ignore")]
    [InlineData("   # App/App.csproj export-ignore")]
    [InlineData("")]
    [InlineData("* text=auto eol=lf")]
    [InlineData("App/App.csproj export-ignored")]
    [InlineData("App/App.csproj Export-Ignore")]
    public void Build_FindsNoExportAttributeWhereNoneIsNamed(string content)
    {
        Assert.Empty(TestAppSource.Describe((".gitattributes", content)).ExportAttributes);
    }

    [Fact]
    public void Build_ReadsEveryGitAttributesFileForEveryKindOfApp()
    {
        AppDescription app = TestAppSource.Describe(
            ("App/.gitattributes", "*.cs export-subst"),
            (".gitattributes", "docs/** export-ignore"),
            (
                "App/App.csproj",
                "<Project><ItemGroup><PackageReference Include=\"Altinn.App.Api\" Version=\"8.11.0\" /></ItemGroup></Project>"
            )
        );

        Assert.IsType<AppDescription.FormsApp.LibraryV8OrEarlier>(app);
        Assert.Equal(
            [(".gitattributes", "export-ignore"), ("App/.gitattributes", "export-subst")],
            app.ExportAttributes.Select(use => (use.File.Value, use.Name))
        );
    }

    // What was read may not be the commit's files, so it refuses before anything is decided from them.
    [Theory]
    [InlineData(null)]
    [InlineData("apiVersion: altinn.studio/v1\nkind: App\nspec:\n  unknown: 1\n")]
    public void AcceptRelease_RefusesAnExportAttributeBeforeAnythingElse(string? spec)
    {
        (string, string)[] files = spec is null
            ? [(".gitattributes", "* export-ignore")]
            : [(".gitattributes", "* export-ignore"), (AppSpec.FilePath, spec)];
        AppDescription app = TestAppSource.Describe(files);

        var refused = Assert.IsType<ReleaseDecision.RefusedExportAttributes>(
            app.AcceptRelease(TestContract.Value, TestContract.Owner)
        );

        Assert.Equal(ExportAttributeKind.ExportIgnore, Assert.Single(refused.Uses).Attribute);
    }
}
