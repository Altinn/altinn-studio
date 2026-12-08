"""The build check: a build of the app in the template's SDK image, scored from MSBuild's output."""

from __future__ import annotations

import subprocess

import pytest

from benchmarks import build_check
from benchmarks.app_templates import template_ids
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
    @pytest.mark.parametrize("template", template_ids())
    def test_the_image_is_the_sdk_of_the_templates_build_stage(self, template):
        """The template decides, so the model cannot pick the image by changing the app's Dockerfile."""
        assert build_check.sdk_image(template).startswith("mcr.microsoft.com/dotnet/sdk:")


class TestTheBuild:
    def _docker(self, monkeypatch, *, returncode: int = 0, stdout: str = "", error: Exception | None = None):
        calls: list[list[str]] = []

        def run(command, **_kwargs):
            calls.append(command)
            if error and len(calls) == 1:
                raise error
            return subprocess.CompletedProcess(command, returncode, stdout, "Error: image not known")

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

    def test_a_build_that_takes_too_long_scores_zero_and_its_container_is_removed(self, monkeypatch, tmp_path):
        calls = self._docker(monkeypatch, error=subprocess.TimeoutExpired("docker", build_check.BUILD_TIMEOUT_SECONDS))

        score = build_score(*build_check.build(tmp_path, "sdk:11.0"))

        container = calls[0][calls[0].index("--name") + 1]
        assert calls[1] == ["docker", "rm", "--force", container]
        assert score.value == 0.0
        assert score.comment == "the build took more than 900 s"
