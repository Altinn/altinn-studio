"""Builds the app that the assistant made for an e2e item, as the deploy build does, and gives the build a score."""

from __future__ import annotations

import subprocess
import sys
from dataclasses import dataclass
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
# NuGet could not reach a package source, which is not a fault of the app.
NUGET_UNREACHABLE = "NU1301"
MAX_LISTED_ERRORS = 10
COMMENT_MAX_CHARS = 2000

# The container copies App/ here, as the Dockerfile copies it to its WORKDIR.
BUILD_DIR = "/build/"
# MSBuild ends each line about the project with the project's path.
PROJECT_SUFFIX = f" [{BUILD_DIR}App.csproj]"


class BuildUnavailable(Exception):
    """Something other than the app under test prevented the build."""


@dataclass(frozen=True)
class BuildResult:
    exit_code: int
    output: str

    @property
    def built(self) -> bool:
        return self.exit_code == 0

    @property
    def errors(self) -> tuple[str, ...]:
        return error_lines(self.output)


def run(app_dir: Path, template: str) -> list[Score]:
    """The build score of the app in `app_dir`, or no score when infrastructure prevented the build."""
    try:
        result = build(app_dir, sdk_image(template))
    except BuildUnavailable as reason:
        print(f"  build check skipped: {reason}", file=sys.stderr)
        return []
    return [build_score(result)]


def sdk_image(template: str) -> str:
    """The image of the build stage in the template's Dockerfile, not the app's."""
    for line in (template_source(template) / "Dockerfile").read_text(encoding="utf-8").splitlines():
        match line.split():
            case ["FROM", image, "AS", "build"]:
                return image
    raise BuildUnavailable(f"the Dockerfile of the {template} template has no build stage")


def build(app_dir: Path, image: str) -> BuildResult:
    command = [
        "docker",
        "run",
        "--rm",
        "--volume",
        f"{app_dir.resolve()}:/src:ro",
        "--volume",
        f"{NUGET_VOLUME}:/root/.nuget/packages",
        image,
        "sh",
        "-c",
        f"cp -r /src/App {BUILD_DIR} && dotnet build {BUILD_DIR}App.csproj --nologo -tl:off",
    ]
    try:
        completed = subprocess.run(command, capture_output=True, text=True, timeout=BUILD_TIMEOUT_SECONDS)
    except FileNotFoundError as error:
        raise BuildUnavailable("docker is not installed") from error
    except subprocess.TimeoutExpired as error:
        raise BuildUnavailable(f"the build took more than {BUILD_TIMEOUT_SECONDS} s") from error
    if completed.returncode == DOCKER_RUN_FAILED:
        raise BuildUnavailable(f"docker could not run {image}: {_last_line(completed.stderr)}")
    if completed.returncode != 0 and NUGET_UNREACHABLE in completed.stdout:
        raise BuildUnavailable("NuGet could not reach a package source")
    return BuildResult(completed.returncode, completed.stdout)


def error_lines(output: str) -> tuple[str, ...]:
    """Each error line once. MSBuild repeats them in the summary at the end."""
    lines = (line.strip().removesuffix(PROJECT_SUFFIX) for line in output.splitlines() if ": error " in line)
    return tuple(dict.fromkeys(line.replace(BUILD_DIR, "App/") for line in lines))


def build_score(result: BuildResult) -> Score:
    if result.built:
        comment = "built"
    elif errors := result.errors:
        more = f" and {len(errors) - MAX_LISTED_ERRORS} more" if len(errors) > MAX_LISTED_ERRORS else ""
        comment = f"{len(errors)} error(s){more}: " + " | ".join(errors[:MAX_LISTED_ERRORS])
    else:
        comment = f"the build failed with exit code {result.exit_code} and no error line: {_last_line(result.output)}"
    return Score(
        name=SCORE_NAME,
        value=1.0 if result.built else 0.0,
        data_type="BOOLEAN",
        comment=comment[:COMMENT_MAX_CHARS],
    )


def _last_line(text: str) -> str:
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    return lines[-1] if lines else "no output"


def _main() -> None:
    """Build one app on disk, as the e2e eval does. Sends nothing to Langfuse."""
    import argparse

    parser = argparse.ArgumentParser(description=_main.__doc__)
    parser.add_argument("app_dir", type=Path, help="the root of an app repository, with App/ in it")
    parser.add_argument("--template", required=True, help="the template the app was made from, e.g. v9")
    args = parser.parse_args()
    for score in run(args.app_dir, args.template):
        print(f"{score.name} = {score.value}  ({score.comment})")


if __name__ == "__main__":
    _main()
