using System.Text.Json;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.StudioctlServer.Studioctl;
using Microsoft.AspNetCore.Http;
using Studioctl.Tests.Upgrade;

namespace Studioctl.Tests.Studioctl;

public sealed class LocalRunAcceptanceTests : IDisposable
{
    private readonly AppFolder _app = new(TestApp.Empty());

    public void Dispose() => _app.Dispose();

    private LocalRunDecision Decide(int? declared = null) => new LocalRunAcceptance().Decide(_app.Root, declared);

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
    public void An_app_on_the_libraries_source_gets_the_runtime_version_the_source_declares()
    {
        using var checkout = new LibrarySourceCheckout();

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(new LocalRunAcceptance().Decide(checkout.App));

        Assert.Equal(9, decision.RuntimeVersion);
        Assert.NotNull(decision.Release);
        Assert.Contains("only with the Altinn.App packages", decision.Release.Reason, StringComparison.Ordinal);
        Assert.Equal(
            [
                "The app references ../../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj.",
                "The app references ../../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj.",
            ],
            decision.Release.Details
        );
        Assert.IsType<LocalRunDecision.OnRuntimeVersion>(new LocalRunAcceptance().Decide(checkout.App, declared: 9));
    }

    [Fact]
    public void An_app_on_the_libraries_source_with_a_spec_file_is_a_forms_app()
    {
        using var checkout = new LibrarySourceCheckout();
        checkout.Write(
            LibrarySourceCheckout.AppFolder + "/deployment/app.yaml",
            "apiVersion: altinn.studio/v1\nkind: App\n"
        );

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(new LocalRunAcceptance().Decide(checkout.App));

        Assert.Equal(9, decision.RuntimeVersion);
    }

    [Fact]
    public void A_runtime_version_the_libraries_source_does_not_declare_is_refused()
    {
        using var checkout = new LibrarySourceCheckout(runtimeVersion: "10");

        var named = Assert.IsType<LocalRunDecision.Refused>(new LocalRunAcceptance().Decide(checkout.App, declared: 9));
        var unknown = Assert.IsType<LocalRunDecision.Refused>(new LocalRunAcceptance().Decide(checkout.App));

        Assert.Equal(
            "--runtime-version 9 doesn't match the Altinn.App libraries' source the app builds, which declares "
                + "runtime version 10. Leave out --runtime-version.",
            named.Release.Reason
        );
        Assert.Contains(
            "declares runtime version 10, which this studioctl",
            unknown.Release.Reason,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void An_app_outside_a_repository_reads_only_its_own_files()
    {
        using var checkout = new LibrarySourceCheckout(repository: false);

        Assert.IsType<LocalRunDecision.WithoutRuntimeVersion>(new LocalRunAcceptance().Decide(checkout.App));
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

    // The libraries packed from a checkout, as the integration tests reference them, which the files can't place.
    [Fact]
    public void An_app_on_a_floating_version_gets_the_runtime_version_the_developer_names()
    {
        Library("*-*");

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide(declared: 9));

        Assert.Equal(9, decision.RuntimeVersion);
        Assert.IsType<LocalRunDecision.WithoutRuntimeVersion>(Decide());
    }

    [Fact]
    public void A_v9_app_gets_runtime_version_9_when_the_developer_names_it()
    {
        Library("9.0.0");

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide(declared: 9));

        Assert.Equal(9, decision.RuntimeVersion);
        Assert.Null(decision.Release);
    }

    [Fact]
    public void A_v8_app_does_not_run_on_the_runtime_version_the_developer_names()
    {
        Library("8.11.0");
        Dockerfile();

        var decision = Assert.IsType<LocalRunDecision.Refused>(Decide(declared: 9));

        Assert.Equal(
            "--runtime-version 9 doesn't match Altinn.App.Api 8.11.0, which doesn't run on runtime version 9. "
                + "Reference a version that does, or leave out --runtime-version.",
            decision.Release.Reason
        );
    }

    [Theory]
    [InlineData(10)]
    [InlineData(8)]
    [InlineData(0)]
    public void A_runtime_version_studioctl_does_not_know_is_refused(int declared)
    {
        Library("*-*");

        var decision = Assert.IsType<LocalRunDecision.Refused>(Decide(declared));

        Assert.StartsWith(
            $"--runtime-version {declared} names a runtime version this studioctl doesn't know.",
            decision.Release.Reason,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_forms_app_that_sets_a_runtime_version_is_refused_with_one_named()
    {
        Dockerfile();
        File.WriteAllText(SpecFile(), "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  runtimeVersion: 9\n");

        var decision = Assert.IsType<LocalRunDecision.Refused>(Decide(declared: 9));

        Assert.Contains("Remove one of them.", decision.Release.Reason, StringComparison.Ordinal);
        Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());
    }

    [Fact]
    public void The_request_carries_the_runtime_version_the_developer_names()
    {
        Library("*-*");
        var request = JsonSerializer.Deserialize<Endpoints.AcceptLocalRunRequest>(
            JsonSerializer.Serialize(new { appRoot = _app.Root, runtimeVersion = 9 }),
            JsonSerializerOptions.Web
        );

        IResult response = Endpoints.AcceptLocalRun(new LocalRunAcceptance(), request);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(response).StatusCode);
        JsonElement result = JsonSerializer.SerializeToElement(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
            JsonSerializerOptions.Web
        );
        Assert.Equal("onRuntimeVersion", result.GetProperty("setup").GetString());
        Assert.Equal(9, result.GetProperty("runtimeVersion").GetInt32());
    }

    [Fact]
    public void A_request_without_a_runtime_version_decides_from_the_files()
    {
        Library("*-*");
        var request = JsonSerializer.Deserialize<Endpoints.AcceptLocalRunRequest>(
            JsonSerializer.Serialize(new { appRoot = _app.Root }),
            JsonSerializerOptions.Web
        );

        IResult response = Endpoints.AcceptLocalRun(new LocalRunAcceptance(), request);

        JsonElement result = JsonSerializer.SerializeToElement(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
            JsonSerializerOptions.Web
        );
        Assert.Equal("withoutRuntimeVersion", result.GetProperty("setup").GetString());
    }

    private string SpecFile()
    {
        string directory = Path.Combine(_app.Root, "deployment");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "app.yaml");
    }
}
