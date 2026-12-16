using Altinn.Studio.Cli.UpgradeV2.V7ToV8;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.UpgradeV2;

public sealed class V8ProjectFrameworkTests
{
    private static Task<UpgradeRun> Run(string xml) =>
        UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Project, xml), new V8ProjectFramework());

    [Fact]
    public async Task UpdatesConditionalTargetsAndDirectReferencesAndAddsWarnings()
    {
        const string project = """
            <Project>
              <PropertyGroup><TargetFramework>net6.0</TargetFramework></PropertyGroup>
              <PropertyGroup Condition="x"><TargetFramework>net9.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include=" altinn.app.api " VERSION="[8.7.0]" />
                <PackageReference Include="Altinn.App.Core" Version="8.0.0" />
                <PackageReference Include="Altinn.App.Api.Experimental" Version="7.2.0" />
                <PackageReference Include="Other" Version="7.2.0" />
              </ItemGroup>
            </Project>
            """;
        var run = await Run(project);
        Assert.Equal(
            project
                .Replace(
                    "net6.0</TargetFramework>",
                    "net8.0</TargetFramework><NoWarn>$(NoWarn);1591;1998</NoWarn>",
                    StringComparison.Ordinal
                )
                .Replace("net9.0", "net8.0", StringComparison.Ordinal)
                .Replace("[8.7.0]", "8.7.0", StringComparison.Ordinal)
                .Replace("8.0.0", "8.7.0", StringComparison.Ordinal),
            run.Text(AppPaths.Project)
        );
        Assert.Equal(4, run.Findings.Count());
    }

    [Theory]
    [InlineData("<NoWarn>CS1591</NoWarn>", "<NoWarn>CS1591;1998</NoWarn>")]
    [InlineData("<NoWarn>1998</NoWarn>", "<NoWarn>1998;1591</NoWarn>")]
    [InlineData("<NoWarn>1591;1998</NoWarn>", "<NoWarn>1591;1998</NoWarn>")]
    [InlineData("<NoWarn>A</NoWarn><NoWarn>B</NoWarn>", "<NoWarn>A</NoWarn><NoWarn>B</NoWarn>")]
    public async Task ChangesOnlyOneUnambiguousWarningList(string before, string after)
    {
        static string Project(string warnings) =>
            $"<Project><PropertyGroup><TargetFrameworks>net6.0;net7.0</TargetFrameworks>{warnings}</PropertyGroup></Project>";
        var run = await Run(Project(before));
        Assert.Equal(Project(after), run.Text(AppPaths.Project));
        Assert.Equal(before != after, run.Findings.Any());
    }

    [Fact]
    public async Task CanAddWarningsWithoutAnExistingPropertyGroup()
    {
        var run = await Run("<Project/>");
        Assert.Contains("<NoWarn>$(NoWarn);1591;1998</NoWarn>", run.Text(AppPaths.Project));
    }
}
