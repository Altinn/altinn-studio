"""Builds the app that the assistant made for an e2e item in the SDK image of the deploy build, and gives it a score."""

from __future__ import annotations

import subprocess
import sys
import uuid
from pathlib import Path

from .app_templates import template_source
from .evaluators import Score

SCORE_NAME = "bench_app_builds"
SCORE_NAMES = (SCORE_NAME,)

BUILD_TIMEOUT_SECONDS = 15 * 60
# The packages that restore downloads, kept between builds.
NUGET_VOLUME = "assistant-bench-nuget"
# The exit code of `docker run` when Docker, and not the command in the container, failed.
DOCKER_RUN_FAILED = 125
# The exit code that timeout(1) gives. The build check uses it when the build takes too long.
TIMED_OUT = 124
# NuGet could not reach a package source, which is not a fault of the app.
NUGET_UNREACHABLE = "NU1301"
COMMENT_MAX_CHARS = 2000

# The container copies App/ here, as the Dockerfile copies it to its WORKDIR.
BUILD_DIR = "/build/"
# MSBuild ends each line about the project with the project's path.
PROJECT_SUFFIX = f" [{BUILD_DIR}App.csproj]"


class BuildUnavailable(Exception):
    """Something other than the app under test prevented the build."""


def run(app_dir: Path, template: str) -> list[Score]:
    """The build score of the app in `app_dir`, or no score when infrastructure prevented the build."""
    try:
        exit_code, output = build(app_dir, sdk_image(template))
    except BuildUnavailable as reason:
        print(f"  build check skipped: {reason}", file=sys.stderr)
        return []
    return [build_score(exit_code, output)]


def sdk_image(template: str) -> str:
    """The image of the build stage in the template's Dockerfile, not the app's."""
    for line in (template_source(template) / "Dockerfile").read_text(encoding="utf-8").splitlines():
        match line.split():
            case ["FROM", image, "AS", "build"]:
                return image
    raise BuildUnavailable(f"the Dockerfile of the {template} template has no build stage")


def build(app_dir: Path, image: str) -> tuple[int, str]:
    """The exit code and the output of the build."""
    container = f"assistant-bench-build-{uuid.uuid4().hex}"
    mounts = ["--volume", f"{app_dir.resolve()}:/src:ro", "--volume", f"{NUGET_VOLUME}:/root/.nuget/packages"]
    script = (
        f"cp -r /src/App {BUILD_DIR} && dotnet build {BUILD_DIR}App.csproj --configuration Release --nologo -tl:off"
    )
    command = ["docker", "run", "--rm", "--name", container, *mounts, image, "sh", "-c", script]
    try:
        completed = subprocess.run(
            command, capture_output=True, encoding="utf-8", errors="replace", timeout=BUILD_TIMEOUT_SECONDS
        )
    except FileNotFoundError as error:
        raise BuildUnavailable("docker is not installed") from error
    except subprocess.TimeoutExpired:
        # The timeout stops only the docker client, so the container is still building.
        subprocess.run(["docker", "rm", "--force", container], capture_output=True)
        return TIMED_OUT, ""
    if completed.returncode == DOCKER_RUN_FAILED:
        raise BuildUnavailable(f"docker could not run {image}: {_last_line(completed.stderr)}")
    if completed.returncode != 0 and NUGET_UNREACHABLE in completed.stdout:
        raise BuildUnavailable("NuGet could not reach a package source")
    return completed.returncode, completed.stdout


def error_lines(output: str) -> tuple[str, ...]:
    """Each error line once. MSBuild repeats them in the summary at the end."""
    lines = (line.strip().removesuffix(PROJECT_SUFFIX) for line in output.splitlines() if ": error " in line)
    return tuple(dict.fromkeys(line.replace(BUILD_DIR, "App/") for line in lines))


def build_score(exit_code: int, output: str) -> Score:
    if exit_code == 0:
        comment = "built"
    elif exit_code == TIMED_OUT:
        comment = f"the build took more than {BUILD_TIMEOUT_SECONDS} s"
    elif errors := error_lines(output):
        comment = f"{len(errors)} error(s): " + " | ".join(errors)
    else:
        comment = f"the build failed with exit code {exit_code} and no error line: {_last_line(output)}"
    return Score(
        name=SCORE_NAME,
        value=1.0 if exit_code == 0 else 0.0,
        data_type="BOOLEAN",
        comment=comment[:COMMENT_MAX_CHARS],
    )


def _last_line(text: str) -> str:
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    return lines[-1] if lines else "no output"
