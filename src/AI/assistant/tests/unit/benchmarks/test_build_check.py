"""The build check: a build of the app in the SDK image that Studio builds it with, scored from MSBuild's output."""

from __future__ import annotations

import subprocess

import pytest

from benchmarks import build_check
from benchmarks.app_templates import template_ids, template_source
from benchmarks.build_check import BuildUnavailable, build_score, error_lines
from benchmarks.evaluators import Score

# MSBuild output, shortened. MSBuild repeats each error in the summary, and an analyzer message that ends with a
# link has no project suffix.
FAILED_OUTPUT = """\
/build/models/model.cs(14,18): warning CS8981: The type name 'model' only contains lower-cased ascii characters. [/build/App.csproj]
/build/logic/Broken.cs(2,39): error CS0103: The name 'Y' does not exist in the current context [/build/App.csproj]
/build/App.csproj : error NU1101: Unable to find package Altinn.App.Nope. [/build/App.csproj]
/build/config/process/process.bpmn(7,5): error ALTINNAPP1000: PDF service task 'Task_1' has nothing to render. (https://docs.altinn.studio/altinnapp1000)

Build FAILED.

/build/logic/Broken.cs(2,39): error CS0103: The name 'Y' does not exist in the current context [/build/App.csproj]
"""


def _project(app_dir, framework: str, library_version: str, assembly: str = "Altinn.Application") -> None:
    (app_dir / "App").mkdir(parents=True, exist_ok=True)
    (app_dir / "App" / "App.csproj").write_text(
        f"<Project><PropertyGroup><TargetFramework>{framework}</TargetFramework>"
        f"<AssemblyName>{assembly}</AssemblyName></PropertyGroup><ItemGroup>"
        f'<PackageReference Include="Altinn.App.Api" Version="{library_version}" /></ItemGroup></Project>'
    )


class TestTheErrorLines:
    def test_each_error_once_with_its_path_in_the_app(self):
        assert error_lines(FAILED_OUTPUT) == (
            "App/logic/Broken.cs(2,39): error CS0103: The name 'Y' does not exist in the current context",
            "App/App.csproj : error NU1101: Unable to find package Altinn.App.Nope.",
            "App/config/process/process.bpmn(7,5): error ALTINNAPP1000: PDF service task 'Task_1' has nothing to "
            "render. (https://docs.altinn.studio/altinnapp1000)",
        )


class TestTheScore:
    def test_a_build_that_exits_with_zero_scores_one(self):
        assert build_score(0, "Build succeeded.") == Score("bench_app_builds", 1.0, "BOOLEAN", "built")

    def test_a_build_with_errors_scores_zero_and_lists_them(self):
        score = build_score(1, FAILED_OUTPUT)

        assert score.value == 0.0
        assert score.comment.startswith("3 error(s): App/logic/Broken.cs(2,39): error CS0103: The name 'Y'")
        assert "App/config/process/process.bpmn(7,5): error ALTINNAPP1000" in score.comment

    def test_a_failure_without_an_error_line_keeps_the_end_of_the_output(self):
        score = build_score(1, "Restoring\nKilled\n")

        assert score.value == 0.0
        assert score.comment == "the build failed with exit code 1 and no error line: Killed"


class TestTheImage:
    def test_the_image_is_the_build_stage_of_the_apps_dockerfile(self, tmp_path):
        (tmp_path / "Dockerfile").write_text(
            "FROM sdk:12.0 AS build\nRUN dotnet publish\n\nFROM aspnet:12.0 AS final\n"
        )

        assert build_check.sdk_image(tmp_path) == "sdk:12.0"

    def test_an_app_without_a_dockerfile_builds_in_the_image_of_studios_default_one(self, tmp_path):
        _project(tmp_path, "net11.0", "9.0.0-preview.18")

        assert build_check.sdk_image(tmp_path) == "ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0"

    @pytest.mark.parametrize("template", template_ids())
    def test_each_template_has_a_build_image(self, template):
        """Each bench app starts as a copy of a template, which has a Dockerfile or builds with Studio's default."""
        image = build_check.sdk_image(template_source(template)) or ""

        assert image.startswith(
            ("mcr.microsoft.com/dotnet/sdk:", "ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:")
        )

    @pytest.mark.parametrize(
        ("dockerfile", "library_version", "assembly"),
        [
            pytest.param("FROM sdk:12.0\n", "9.0.0", "Altinn.Application", id="a Dockerfile without a build stage"),
            pytest.param(None, "8.12.19", "Altinn.Application", id="a v8 app without a Dockerfile"),
            pytest.param(None, "9.0.0", "App", id="a v9 app of another assembly without a Dockerfile"),
        ],
    )
    def test_an_app_without_a_build_image_scores_zero(self, tmp_path, dockerfile, library_version, assembly):
        _project(tmp_path, "net11.0", library_version, assembly)
        if dockerfile:
            (tmp_path / "Dockerfile").write_text(dockerfile)

        assert build_check.run(tmp_path) == [Score("bench_app_builds", 0.0, "BOOLEAN", build_check.NO_BUILD_IMAGE)]


class TestTheBuild:
    def _docker(
        self,
        monkeypatch,
        *,
        returncode: int = 0,
        stdout: str = "",
        stderr: str = "Error: image not known",
        error: Exception | None = None,
    ):
        calls: list[list[str]] = []

        def run(command, **_kwargs):
            calls.append(command)
            if error and len(calls) == 1:
                raise error
            return subprocess.CompletedProcess(command, returncode, stdout, stderr)

        monkeypatch.setattr(build_check.subprocess, "run", run)
        return calls

    def test_the_app_is_mounted_read_only(self, monkeypatch, tmp_path):
        calls = self._docker(monkeypatch)

        build_check.build(tmp_path, "sdk:11.0")

        assert f"{tmp_path.resolve()}:/src:ro" in calls[0]
        assert "sdk:11.0" in calls[0]

    def test_the_build_uses_the_configuration_of_the_deploy_build(self, monkeypatch, tmp_path):
        calls = self._docker(monkeypatch)

        build_check.build(tmp_path, "sdk:11.0")

        assert "--configuration Release" in calls[0][-1]

    @pytest.mark.parametrize(
        ("docker", "reason"),
        [
            ({"error": FileNotFoundError("docker")}, "docker is not installed"),
            ({"returncode": build_check.DOCKER_RUN_FAILED}, "docker could not run sdk:11.0: Error: image not known"),
            ({"returncode": 1, "stdout": "App.csproj : error NU1301: Unable to load the service index"}, "NuGet"),
        ],
    )
    def test_infrastructure_is_not_scored_as_the_app(self, monkeypatch, tmp_path, docker, reason):
        self._docker(monkeypatch, **docker)

        with pytest.raises(BuildUnavailable, match=reason):
            build_check.build(tmp_path, "sdk:11.0")

    def test_an_image_that_does_not_exist_scores_zero(self, monkeypatch, tmp_path):
        stderr = "Error: reading manifest 12.0 in mcr.microsoft.com/dotnet/sdk: manifest unknown"
        self._docker(monkeypatch, returncode=build_check.DOCKER_RUN_FAILED, stderr=stderr)

        score = build_score(*build_check.build(tmp_path, "mcr.microsoft.com/dotnet/sdk:12.0"))

        assert score.value == 0.0
        assert score.comment == f"the build image does not exist: {stderr}"

    def test_a_build_that_takes_too_long_scores_zero_and_its_container_is_removed(self, monkeypatch, tmp_path):
        calls = self._docker(monkeypatch, error=subprocess.TimeoutExpired("docker", build_check.BUILD_TIMEOUT_SECONDS))

        score = build_score(*build_check.build(tmp_path, "sdk:11.0"))

        container = calls[0][calls[0].index("--name") + 1]
        assert calls[1] == ["docker", "rm", "--force", container]
        assert score.value == 0.0
        assert score.comment == "the build took more than 900 s"
