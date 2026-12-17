using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.StudioctlServer.Studioctl;
using Studioctl.Tests.Upgrade;

namespace Studioctl.Tests.Studioctl;

public sealed class LocalRunAcceptanceTests : IDisposable
{
    private readonly AppFolder _app = new(TestApp.Empty());

    public void Dispose() => _app.Dispose();

    private LocalRunDecision Decide() => new LocalRunAcceptance().Decide(_app.Root);

    // A project as the template has it, which Studio's default Dockerfile builds.
    private void Library(string version, string assemblyName = "Altinn.Application") =>
        _app.Write(
            "App/App.csproj",
            $"""<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework><AssemblyName>{assemblyName}</AssemblyName></PropertyGroup><ItemGroup><PackageReference Include="Altinn.App.Api" Version="{version}" /></ItemGroup></Project>"""
        );

    private void Dockerfile() => File.WriteAllText(Path.Combine(_app.Root, "Dockerfile"), "FROM scratch\n");

    [Theory]
    [InlineData("8.11.0")]
    [InlineData("8.*")]
    public void A_v8_app_gets_the_v8_setup(string version)
    {
        Library(version);
        Dockerfile();

        var decision = Assert.IsType<LocalRunDecision.WithoutRuntimeVersion>(Decide());

        Assert.Null(decision.Release);
    }

    [Fact]
    public void A_v9_app_gets_the_setup_of_runtime_version_9()
    {
        Library("9.0.0");

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.Equal(9, decision.RuntimeVersion);
        Assert.Null(decision.Release);
    }

    [Fact]
    public void A_v8_app_without_a_dockerfile_runs_with_what_would_refuse_its_release()
    {
        Library("8.11.0");

        var decision = Assert.IsType<LocalRunDecision.WithoutRuntimeVersion>(Decide());

        Assert.NotNull(decision.Release);
        Assert.Contains("only an app on a runtime version", decision.Release.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_v9_app_that_the_default_dockerfile_does_not_start_runs_with_what_would_refuse_its_release()
    {
        Library("9.0.0", assemblyName: "App");

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.NotNull(decision.Release);
        Assert.Contains("App/App.csproj builds App.dll", decision.Release.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_with_an_export_attribute_runs_with_what_would_refuse_its_release()
    {
        Library("9.0.0");
        File.WriteAllText(Path.Combine(_app.Root, ".gitattributes"), "App/App.csproj export-ignore\n");

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.Equal(9, decision.RuntimeVersion);
        Assert.NotNull(decision.Release);
        Assert.Contains("export attribute", decision.Release.Reason, StringComparison.Ordinal);
        Assert.Equal([".gitattributes sets export-ignore."], decision.Release.Details);
    }

    [Fact]
    public void A_forms_app_with_an_invalid_spec_file_runs_with_what_would_refuse_its_release()
    {
        Library("9.0.0");
        File.WriteAllText(SpecFile(), "spec: [unclosed");

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.NotNull(decision.Release);
        Assert.StartsWith("deployment/app.yaml is not valid", decision.Release.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_whose_runtime_version_is_in_an_invalid_spec_file_does_not_run()
    {
        Dockerfile();
        File.WriteAllText(SpecFile(), "spec: [unclosed");

        var decision = Assert.IsType<LocalRunDecision.Refused>(Decide());

        Assert.Contains("runtime version the app sets there is not known", decision.Release.Reason);
        Assert.NotEmpty(decision.Release.Details);
    }

    [Theory]
    [InlineData("../../altinn-studio/src/App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj")]
    [InlineData(@"..\..\app-lib-dotnet\src\Altinn.App.Core\Altinn.App.Core.csproj")]
    public void An_app_that_builds_the_libraries_from_source_runs_on_the_newest_runtime_version(string reference)
    {
        _app.Write(
            "App/App.csproj",
            $"""<Project><ItemGroup><ProjectReference Include="{reference}" /></ItemGroup></Project>"""
        );

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.Equal(9, decision.RuntimeVersion);
        Assert.NotNull(decision.Release);
        Assert.Contains($"from their source, {reference}", decision.Release.Reason, StringComparison.Ordinal);
        Assert.Contains("only with the Altinn.App packages", decision.Release.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_problem_in_the_spec_file_is_described_where_it_is_with_its_values()
    {
        Library("9.0.0");
        File.WriteAllText(
            SpecFile(),
            "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  scaling:\n    horizontal:\n      fixed:\n"
                + "        replicas: 99\n  colour: blue\n"
        );

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.NotNull(decision.Release);
        Assert.Contains(
            "/spec/scaling/horizontal/fixed/replicas: 99 is not allowed here. Write a number from 0 to 50.",
            decision.Release.Details
        );
        Assert.Contains(
            decision.Release.Details,
            d =>
                d.StartsWith(
                    "/spec/colour: The field colour does not belong here. Use one of ",
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public void A_file_git_ignores_is_not_read()
    {
        Library("9.0.0");
        File.WriteAllText(Path.Combine(_app.Root, ".gitignore"), "generated/\n");
        Directory.CreateDirectory(Path.Combine(_app.Root, "generated"));
        File.WriteAllText(Path.Combine(_app.Root, "generated", ".gitattributes"), "* export-ignore\n");
        UpgradeCheckout.CommitEverything(_app);

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.Null(decision.Release);
    }

    private string SpecFile()
    {
        string directory = Path.Combine(_app.Root, "deployment");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "app.yaml");
    }
}
