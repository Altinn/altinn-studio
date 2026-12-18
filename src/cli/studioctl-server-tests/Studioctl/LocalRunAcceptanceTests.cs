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
    public void A_v9_app_without_a_dockerfile_is_built_with_studios_default_of_its_line()
    {
        Library("9.0.0");

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.Equal("9-11.0", decision.DefaultDockerfile?.Name);
    }

    [Fact]
    public void A_v9_app_with_a_dockerfile_is_built_with_its_own()
    {
        Library("9.0.0");
        Dockerfile();

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.Null(decision.DefaultDockerfile);
    }

    [Fact]
    public void A_v9_app_that_the_default_dockerfile_does_not_start_gets_no_default()
    {
        Library("9.0.0", assemblyName: "App");

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.Null(decision.DefaultDockerfile);
    }

    [Fact]
    public void The_response_carries_studios_default_dockerfile_for_an_app_without_one()
    {
        Library("9.0.0");

        JsonElement result = Respond(new { appRoot = _app.Root });

        JsonElement dockerfile = result.GetProperty("defaultDockerfile");
        Assert.Equal("9-11.0", dockerfile.GetProperty("line").GetString());
        Assert.Contains(
            "FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build",
            dockerfile.GetProperty("dockerfile").GetString(),
            StringComparison.Ordinal
        );
        Assert.Contains("global.json", dockerfile.GetProperty("dockerignore").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_response_carries_no_default_dockerfile_for_an_app_with_one()
    {
        Library("9.0.0");
        Dockerfile();

        JsonElement result = Respond(new { appRoot = _app.Root });

        Assert.Equal(JsonValueKind.Null, result.GetProperty("defaultDockerfile").ValueKind);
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

    // A route under the runtime's paths makes the file invalid for every app.
    [Fact]
    public void A_route_under_the_path_of_the_runtime_is_described()
    {
        Library("9.0.0");
        File.WriteAllText(
            SpecFile(),
            "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  routes:\n    paths: [/api/, /runtime/]\n"
        );

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.NotNull(decision.Release);
        Assert.Equal(
            [
                "/spec/routes/paths/1: /runtime/ is under /runtime/, which the runtime answers under. Use a path "
                    + "outside /runtime/.",
            ],
            decision.Release.Details
        );
    }

    // A release is for the service owner the app's metadata names, as Designer's is for the repository's owner.
    [Fact]
    public void A_route_under_the_path_of_the_service_owners_apps_is_described()
    {
        Library("9.0.0");
        _app.Write("App/config/applicationmetadata.json", "{\"id\": \"ttd/example-app\", \"org\": \"ttd\"}");
        File.WriteAllText(
            SpecFile(),
            "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  routes:\n    paths: [/api/, /ttd/other-app/]\n"
        );

        var decision = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.NotNull(decision.Release);
        Assert.Equal(
            "deployment/app.yaml has routes under /ttd/, where each app of the service owner answers under its own "
                + "path. The app answers under its own path without a route. Use paths outside /ttd/.",
            decision.Release.Reason
        );
        Assert.Equal(["/spec/routes/paths/1: /ttd/other-app/"], decision.Release.Details);
    }

    // Without metadata that names a service owner, the release's owner is not known, and the route is not refused.
    [Fact]
    public void A_route_under_a_path_like_the_service_owners_apps_is_taken_without_metadata()
    {
        Library("9.0.0");
        File.WriteAllText(
            SpecFile(),
            "apiVersion: altinn.studio/v1\nkind: App\nspec:\n  routes:\n    paths: [/api/, /ttd/other-app/]\n"
        );

        Assert.Null(Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide()).Release);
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

    // The v9 libraries name runtime version 9 themselves when an IDE or dotnet run starts the app, so naming it changes
    // nothing for an app whose files show a version of the libraries on it.
    [Theory]
    [InlineData("9.0.0-rc.1", "Altinn.Application")]
    [InlineData("9.0.0", "Altinn.Application")]
    [InlineData("9.4.2", "Altinn.Application")]
    [InlineData("[9.0.0]", "Altinn.Application")]
    [InlineData("9.0.0", "App")]
    public void A_v9_app_gets_the_same_setup_when_runtime_version_9_is_named(string version, string assemblyName)
    {
        Library(version, assemblyName);

        var named = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide(declared: 9));
        var fromFiles = Assert.IsType<LocalRunDecision.OnRuntimeVersion>(Decide());

        Assert.Equal(9, named.RuntimeVersion);
        Assert.Equal(fromFiles.RuntimeVersion, named.RuntimeVersion);
        Assert.Equal(fromFiles.Release?.Reason, named.Release?.Reason);
        Assert.Equal(fromFiles.Release?.Details, named.Release?.Details);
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

    private static JsonElement Respond(object body)
    {
        var request = JsonSerializer.Deserialize<Endpoints.AcceptLocalRunRequest>(
            JsonSerializer.Serialize(body),
            JsonSerializerOptions.Web
        );
        IResult response = Endpoints.AcceptLocalRun(new LocalRunAcceptance(), request);
        return JsonSerializer.SerializeToElement(
            Assert.IsAssignableFrom<IValueHttpResult>(response).Value,
            JsonSerializerOptions.Web
        );
    }

    private string SpecFile()
    {
        string directory = Path.Combine(_app.Root, "deployment");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "app.yaml");
    }
}
