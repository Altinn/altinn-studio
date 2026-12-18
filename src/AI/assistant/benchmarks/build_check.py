"""Builds the app that the assistant made for an e2e item in the SDK image that Studio builds it with, and scores it."""

from __future__ import annotations

import re
import subprocess
import sys
import uuid
from pathlib import Path

from agents.altinn.app_version import detect_app_major_version

from .app_templates import TEMPLATES_DIR
from .evaluators import Score

SCORE_NAME = "bench_app_builds"
SCORE_NAMES = (SCORE_NAME,)

BUILD_TIMEOUT_SECONDS = 15 * 60
# The packages that restore downloads, kept between builds.
NUGET_VOLUME = "assistant-bench-nuget"
# The exit code of `docker run` when Docker, and not the command in the container, failed.
DOCKER_RUN_FAILED = 125
# What Docker and Podman write when the image does not exist, which is a fault of the app's Dockerfile or project.
IMAGE_MISSING = ("manifest unknown", "requested access to the resource is denied")
# The exit code that timeout(1) gives. The build check uses it when the build takes too long.
TIMED_OUT = 124
# NuGet could not reach a package source, which is not a fault of the app.
NUGET_UNREACHABLE = "NU1301"
COMMENT_MAX_CHARS = 2000
NO_BUILD_IMAGE = "the app has no Dockerfile with a build stage (FROM ... AS build), and Studio has no default for it"

# The container copies App/ here and builds it.
BUILD_DIR = "/build/"
# MSBuild ends each line about the project with the project's path.
PROJECT_SUFFIX = f" [{BUILD_DIR}App.csproj]"
# The FROM line of the stage that builds the app. Docker reads its keywords and stage names in any case.
BUILD_STAGE = re.compile(r"^FROM\s+(\S+)\s+AS\s+build\s*$", re.IGNORECASE | re.MULTILINE)
# Studio's default Dockerfile for an app without one, in the folder of each line of forms app base images.
BASE_IMAGES_DIR = TEMPLATES_DIR.parent / "base-images"
TARGET_FRAMEWORK = re.compile(r"<TargetFramework>net(\d+\.\d+)</TargetFramework>")
# The assembly that Studio's default Dockerfile starts, ReleaseDockerfile.FormsAppDefault.AssemblyName.
DEFAULT_ASSEMBLY = re.compile(r"<AssemblyName>Altinn\.Application</AssemblyName>")


class BuildUnavailable(Exception):
    """Something other than the app under test prevented the build."""


def run(app_dir: Path) -> list[Score]:
    """The build score of the app in `app_dir`, or no score when infrastructure prevented the build."""
    image = sdk_image(app_dir)
    if image is None:
        return [_score(False, NO_BUILD_IMAGE)]
    try:
        exit_code, output = build(app_dir, image)
    except BuildUnavailable as reason:
        print(f"  build check skipped: {reason}", file=sys.stderr)
        return []
    return [build_score(exit_code, output)]


def sdk_image(app_dir: Path) -> str | None:
    """The build stage image of the app's Dockerfile, or of Studio's default one when the app has none."""
    dockerfile = app_dir / "Dockerfile"
    if not dockerfile.is_file():
        dockerfile = default_dockerfile(app_dir)
    if dockerfile is None or not dockerfile.is_file():
        return None
    stage = BUILD_STAGE.search(dockerfile.read_text(encoding="utf-8"))
    return stage.group(1) if stage else None


def default_dockerfile(app_dir: Path) -> Path | None:
    """The path of Studio's default Dockerfile for the app's base image line, or None if the default does not fit."""
    project = app_dir / "App" / "App.csproj"
    text = project.read_text(encoding="utf-8") if project.is_file() else ""
    framework = TARGET_FRAMEWORK.search(text)
    if framework is None or not DEFAULT_ASSEMBLY.search(text):
        return None
    return BASE_IMAGES_DIR / f"{detect_app_major_version(str(app_dir))}-{framework.group(1)}" / "app.Dockerfile"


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
        if any(marker in completed.stderr for marker in IMAGE_MISSING):
            return DOCKER_RUN_FAILED, completed.stderr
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
    elif exit_code == DOCKER_RUN_FAILED:
        comment = f"the build image does not exist: {_last_line(output)}"
    elif errors := error_lines(output):
        comment = f"{len(errors)} error(s): " + " | ".join(errors)
    else:
        comment = f"the build failed with exit code {exit_code} and no error line: {_last_line(output)}"
    return _score(exit_code == 0, comment)


def _score(built: bool, comment: str) -> Score:
    return Score(
        name=SCORE_NAME,
        value=1.0 if built else 0.0,
        data_type="BOOLEAN",
        comment=comment[:COMMENT_MAX_CHARS],
    )


def _last_line(text: str) -> str:
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    return lines[-1] if lines else "no output"
