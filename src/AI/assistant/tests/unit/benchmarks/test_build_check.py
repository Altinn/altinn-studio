"""The build check: a build of the app in the template's SDK image, scored from MSBuild's output."""

from __future__ import annotations

import subprocess
from pathlib import Path

import pytest

from benchmarks import build_check
from benchmarks.app_templates import template_ids
from benchmarks.build_check import BuildResult, BuildUnavailable, build_score, error_lines

# Real output of a v9 build, shortened. MSBuild repeats each diagnostic in the summary, and an analyzer
# message that ends with a link has no project suffix.
FAILED_OUTPUT = """\
  Determining projects to restore...
  Restored /build/App.csproj (in 460 ms).
/build/models/model.cs(14,18): warning CS8981: The type name 'model' only contains lower-cased ascii characters. [/build/App.csproj]
/build/logic/Broken.cs(2,39): error CS0103: The name 'Y' does not exist in the current context [/build/App.csproj]
/build/config/process/process.bpmn(7,5): error ALTINNAPP1000: PDF service task 'Task_1' has nothing to render. (https://docs.altinn.studio/altinnapp1000)

Build FAILED.

/build/models/model.cs(14,18): warning CS8981: The type name 'model' only contains lower-cased ascii characters. [/build/App.csproj]
/build/logic/Broken.cs(2,39): error CS0103: The name 'Y' does not exist in the current context [/build/App.csproj]
/build/config/process/process.bpmn(7,5): error ALTINNAPP1000: PDF service task 'Task_1' has nothing to render. (https://docs.altinn.studio/altinnapp1000)
    1 Warning(s)
    2 Error(s)
"""


class TestTheErrorLines:
    def test_each_error_once_with_its_path_in_the_app(self):
        assert error_lines(FAILED_OUTPUT) == (
            "App/logic/Broken.cs(2,39): error CS0103: The name 'Y' does not exist in the current context",
            "App/config/process/process.bpmn(7,5): error ALTINNAPP1000: PDF service task 'Task_1' has nothing to "
            "render. (https://docs.altinn.studio/altinnapp1000)",
        )

    def test_an_error_without_a_file_is_kept(self):
        line = "/build/App.csproj : error NU1101: Unable to find package Altinn.App.Nope. [/build/App.csproj]"

        assert error_lines(line) == ("App/App.csproj : error NU1101: Unable to find package Altinn.App.Nope.",)


class TestTheScore:
    def test_a_build_that_exits_with_zero_scores_one(self):
        score = build_score(BuildResult(0, "Build succeeded."))

        assert (score.name, score.value, score.data_type, score.comment) == (
            "bench_app_builds",
            1.0,
            "BOOLEAN",
            "built",
        )

    def test_a_build_with_errors_scores_zero_and_lists_them(self):
        score = build_score(BuildResult(1, FAILED_OUTPUT))

        assert score.value == 0.0
        assert score.comment.startswith("2 error(s): App/logic/Broken.cs(2,39): error CS0103: The name 'Y'")
        assert "App/config/process/process.bpmn(7,5): error ALTINNAPP1000" in score.comment

    def test_a_failure_without_an_error_line_keeps_the_end_of_the_output(self):
        score = build_score(BuildResult(1, "Restoring\nKilled\n"))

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
            if error:
                raise error
            return subprocess.CompletedProcess(command, returncode, stdout, "Error: image not known")

        monkeypatch.setattr(build_check.subprocess, "run", run)
        return calls

    def test_the_app_is_mounted_read_only(self, monkeypatch, tmp_path):
        calls = self._docker(monkeypatch)

        build_check.build(tmp_path, "sdk:11.0")

        assert f"{tmp_path.resolve()}:/src:ro" in calls[0]
        assert "sdk:11.0" in calls[0]

    @pytest.mark.parametrize(
        ("docker", "reason"),
        [
            ({"error": FileNotFoundError("docker")}, "docker is not installed"),
            ({"returncode": 125}, "docker could not run sdk:11.0: Error: image not known"),
            ({"returncode": 1, "stdout": "App.csproj : error NU1301: Unable to load the service index"}, "NuGet"),
        ],
    )
    def test_infrastructure_is_not_scored_as_the_app(self, monkeypatch, tmp_path, docker, reason):
        self._docker(monkeypatch, **docker)

        with pytest.raises(BuildUnavailable, match=reason):
            build_check.build(tmp_path, "sdk:11.0")

    def test_an_unavailable_build_gives_no_score(self, monkeypatch, tmp_path: Path):
        self._docker(monkeypatch, error=FileNotFoundError("docker"))

        assert build_check.run(tmp_path, "v9") == []
