"""Builds the app that an e2e item made, as the deploy build does, and scores it.

The app library has analyzers that run in the build. In v9 they check applicationmetadata.json, process.bpmn, the
policy and the configuration of each task, so a v9 build checks much more than the C# code. The v8 library has
almost no analyzers.

The build runs in the .NET SDK image of the template's build stage, with the app mounted read-only. MSBuild runs what
the project file says, and the model can change the project file.
"""

from __future__ import annotations

import re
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

BUILD_STAGE = re.compile(r"^FROM\s+(\S+)\s+AS\s+build\s*$", re.IGNORECASE | re.MULTILINE)
# MSBuild's console format: `<file>(<line>,<column>): error CS0103: <message> [<project>]`.
DIAGNOSTIC = re.compile(
    r"^(?P<where>.*?)\s*:\s+(?P<severity>error|warning)\s+(?P<code>[A-Za-z]+\d+)\s*:\s*(?P<message>.*?)"
    r"(?:\s+\[[^\]]*\])?\s*$"
)
# The container copies App/ here, as the Dockerfile copies it to its WORKDIR.
BUILD_DIR = "/build/"


class BuildUnavailable(Exception):
    """Something other than the app under test prevented the build."""


@dataclass(frozen=True)
class Diagnostic:
    severity: str
    code: str
    where: str
    message: str


@dataclass(frozen=True)
class BuildResult:
    exit_code: int
    diagnostics: tuple[Diagnostic, ...]
    output: str = ""

    @property
    def errors(self) -> tuple[Diagnostic, ...]:
        return tuple(d for d in self.diagnostics if d.severity == "error")

    @property
    def warnings(self) -> tuple[Diagnostic, ...]:
        return tuple(d for d in self.diagnostics if d.severity == "warning")

    @property
    def built(self) -> bool:
        return self.exit_code == 0 and not self.errors


def run(app_dir: Path, template: str) -> list[Score]:
    """The build score of the app in `app_dir`, or no score when infrastructure prevented the build."""
    try:
        result = build(app_dir, sdk_image(template))
    except BuildUnavailable as reason:
        print(f"  build check skipped: {reason}", file=sys.stderr)
        return []
    return [build_score(result)]


def sdk_image(template: str) -> str:
    """The image of the build stage in the template's Dockerfile.

    The template decides, not the built app, so the model cannot pick the image.
    """
    match = BUILD_STAGE.search((template_source(template) / "Dockerfile").read_text(encoding="utf-8"))
    if match is None:
        raise BuildUnavailable(f"the Dockerfile of the {template} template has no build stage")
    return match.group(1)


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
    diagnostics = parse_diagnostics(completed.stdout)
    if any(d.code == NUGET_UNREACHABLE for d in diagnostics):
        raise BuildUnavailable("NuGet could not reach a package source")
    return BuildResult(completed.returncode, diagnostics, completed.stdout)


def parse_diagnostics(output: str) -> tuple[Diagnostic, ...]:
    """Each diagnostic once. MSBuild repeats them in the summary at the end."""
    found: dict[Diagnostic, None] = {}
    for line in output.splitlines():
        if match := DIAGNOSTIC.match(line.strip()):
            where = match["where"].replace(BUILD_DIR, "App/")
            found[Diagnostic(match["severity"], match["code"], where, match["message"])] = None
    return tuple(found)


def build_score(result: BuildResult) -> Score:
    if result.built:
        comment = "built"
    elif errors := result.errors:
        listed = [f"{d.code} {d.where}: {d.message}" for d in errors[:MAX_LISTED_ERRORS]]
        more = f" and {len(errors) - MAX_LISTED_ERRORS} more" if len(errors) > MAX_LISTED_ERRORS else ""
        comment = f"{len(errors)} error(s){more}: " + " | ".join(listed)
    else:
        comment = f"the build failed with exit code {result.exit_code} and no error line: {_last_line(result.output)}"
    if warnings := result.warnings:
        comment += f". Warnings: {', '.join(sorted({d.code for d in warnings}))}"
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
