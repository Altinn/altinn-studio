"""Find out if a change needs a new benchmark baseline."""

from __future__ import annotations

import ast
import fnmatch
import subprocess
import sys
import traceback
from collections import Counter
from collections.abc import Callable
from dataclasses import dataclass, field, replace
from pathlib import Path

from benchmarks.baseline import BASELINE_COMMAND
from benchmarks.provenance import NOT_RECORDED, SETTING_WORDS

ASSISTANT_ROOT = Path(__file__).resolve().parents[1]

DEFAULT_BASE_REF = "origin/main"

# Gets an assistant-relative path. Returns None if the file does not exist.
SourceReader = Callable[[str], str | None]

# Returns the hash of each setting in HASHES. None means that the hash failed.
Measure = Callable[[], dict[str, str | None]]

# `runner check` records the same hashes, so the two cannot disagree.
HASHES: tuple[tuple[str, str], ...] = (
    ("system_prompt", "the system prompt of the assistant, with the skill list, for each app version and session mode"),
    ("tools", "the tool schemas and the skill text of the assistant"),
)

EVALS_URL = "https://github.com/Altinn/altinn-studio/blob/main/src/AI/assistant/benchmarks/EVALS.md#what-ci-does"
CHECK_COMMAND = 'python -m benchmarks.runner check --include-e2e --label "<your change>"'

# The paths are assistant-relative, and the first rule that matches applies. The second value is a
# key of SETTING_WORDS. The system prompt and the tools have no path rule, because the check
# compares their hashes with BASELINE.json.
NEW_BASELINE_RULES: tuple[tuple[str, str, str], ...] = (
    (
        "benchmarks/datasets/*",
        "dataset",
        "the items that each score comes from",
    ),
    (
        "benchmarks/assets/*",
        "dataset",
        "a file that a test item sends to the model, or its source",
    ),
    (
        "benchmarks/decisions.py",
        "evaluators",
        "the scores of the request gate",
    ),
    (
        "benchmarks/planner.py",
        "evaluators",
        "the scores of a plan, a spec and a query",
    ),
    (
        "benchmarks/generation.py",
        "evaluators",
        "the scores of a replayed step of the agent loop",
    ),
    (
        "benchmarks/evaluators.py",
        "evaluators",
        "the structural checks of a built app",
    ),
    (
        "benchmarks/app_checks.py",
        "evaluators",
        "the skill scores of a built app",
    ),
    (
        "benchmarks/app_model.py",
        "evaluators",
        "how the benchmark reads a built app",
    ),
    (
        "benchmarks/bench_app.py",
        "evaluators",
        "the app that an end-to-end item starts from",
    ),
    (
        "benchmarks/app_templates.py",
        "evaluators",
        "the app templates of the end-to-end evals",
    ),
    (
        "benchmarks/outputs.py",
        "evaluators",
        "which differences in an output count as a change",
    ),
    (
        "benchmarks/build_check.py",
        "evaluators",
        "the check that a built app compiles",
    ),
    (
        "agents/prompts/*.md",
        "prompts",
        "a prompt that the assistant or a judge gets from Langfuse",
    ),
    (
        "agents/prompts/*/*.md",
        "prompts",
        "a prompt that the assistant or a judge gets from Langfuse",
    ),
)

# Documentation and loader code sit beside the prompts without being one.
IGNORED: tuple[str, ...] = ("*/README.md", "README.md", "agents/prompts/loader.py")

ASSISTANT_RULES: tuple[tuple[str, str, str], ...] = (
    (
        "benchmarks/manifest.py",
        "manifest",
        "the behaviors and the evals that test them",
    ),
    (
        "shared/config/base_config.py",
        "models",
        "which model each role uses, and its settings",
    ),
    (
        "agents/core/*",
        "code",
        "the agent loop or a model adapter",
    ),
    (
        "agents/services/*",
        "code",
        "a service of the assistant, such as the request gate",
    ),
    (
        "agents/workflows/*",
        "code",
        "the pipeline that extracts a spec from a form",
    ),
    (
        "agents/altinn/*",
        "code",
        "how the assistant writes or validates a layout",
    ),
)


@dataclass(frozen=True)
class CheckResult:
    headline: str
    body: tuple[str, ...] = ()
    details: tuple[str, ...] = ()
    fails: bool = False

    def text(self) -> str:
        lines = [self.headline]
        if self.body:
            lines += ["", *self.body]
        if self.details:
            lines += ["", "Details:", *(f"  {line}" for line in self.details)]
        return "\n".join(lines)


@dataclass(frozen=True)
class Hit:
    path: str
    kind: str
    because: str
    needs_new_baseline: bool


@dataclass(frozen=True)
class Drift:
    setting: str
    baseline: str
    # None if the hash failed.
    current: str | None
    because: str


@dataclass(frozen=True)
class Impact:
    hits: tuple[Hit, ...]
    # Python files that match a rule. In these files, only docstrings, comments or formatting changed.
    docs_only: tuple[str, ...] = field(default_factory=tuple)
    # Hashes of this checkout that are not equal to the hashes in BASELINE.json.
    drift: tuple[Drift, ...] = field(default_factory=tuple)

    @property
    def baseline_hits(self) -> tuple[Hit, ...]:
        return tuple(h for h in self.hits if h.needs_new_baseline)

    @property
    def assistant_hits(self) -> tuple[Hit, ...]:
        return tuple(h for h in self.hits if not h.needs_new_baseline)

    @property
    def needs_new_baseline(self) -> bool:
        return bool(self.baseline_hits or self.drift)

    @property
    def needs_check(self) -> bool:
        return bool(self.hits or self.drift)

    @property
    def kinds(self) -> tuple[str, ...]:
        return tuple(sorted({h.kind for h in self.hits} | {d.setting for d in self.drift}))

    def explain(self, *, has_new_baseline_file: bool = False, baseline_label: str | None = None) -> CheckResult:
        """Say what the change means for the baseline. `baseline_label` names the run in BASELINE.json."""
        details = self._details(baseline_label)
        if not self.needs_check:
            return CheckResult("This change needs no new baseline and no benchmark run.", details=details)
        if not self.needs_new_baseline:
            return self._assistant_only(details)
        failed = tuple(d for d in self.drift if d.current is None)
        if failed:
            return _failed_hash(failed, details)
        if has_new_baseline_file and not self.drift:
            return CheckResult(
                "This change needs a new baseline, and it has one.",
                body=(*self._why_new_baseline(), "", "BASELINE.json also changes, so later runs compare with it."),
                details=details,
            )
        return self._needs_new_baseline(has_new_baseline_file, details)

    def _details(self, baseline_label: str | None) -> tuple[str, ...]:
        details: list[str] = []
        if baseline_label:
            details.append(f"Baseline: {baseline_label}")
        if self.drift:
            width = max(len(d.setting) for d in self.drift)
            details.append("Hashes, in the baseline and in this change:")
            details.extend(f"  {d.setting:<{width}}  {d.baseline}  {d.current or 'failed'}" for d in self.drift)
        if self.assistant_hits:
            details.append("Changed files that affect the assistant:")
            details.extend(f"  {hit.path}" for hit in self.assistant_hits)
        if self.docs_only:
            details.append("Only docstrings, comments or formatting changed in these files, so they do not count:")
            details.extend(f"  {path}" for path in self.docs_only)
        return tuple(details)

    def _assistant_only(self, details: tuple[str, ...]) -> CheckResult:
        files_per_reason = Counter(hit.because for hit in self.assistant_hits)
        return CheckResult(
            "This change needs no new baseline.",
            body=(
                "This change affects the assistant, so the scores can change:",
                *(f"  - {reason} ({n} file{'' if n == 1 else 's'})" for reason, n in files_per_reason.items()),
                "",
                "Before you merge, run the benchmark and compare the result with the baseline:",
                f"  {CHECK_COMMAND}",
            ),
            details=details,
        )

    def _why_new_baseline(self) -> list[str]:
        lines: list[str] = []
        if self.baseline_hits:
            lines.append("This change affects how the benchmark gives scores:")
            lines.extend(f"  - {h.path} ({SETTING_WORDS[h.kind]}): {h.because}" for h in self.baseline_hits)
        if self.drift:
            if lines:
                lines.append("")
            lines.append("These parts of the assistant are different from the run in BASELINE.json:")
            lines.extend(f"  - {drift.because}" for drift in self.drift)
        return lines

    def _needs_new_baseline(self, has_new_baseline_file: bool, details: tuple[str, ...]) -> CheckResult:
        if has_new_baseline_file:
            headline = "The new BASELINE.json is not from this code."
        elif self.baseline_hits:
            headline = "This change needs a new baseline."
        else:
            headline = "BASELINE.json is out of date."
        body = self._why_new_baseline()
        if has_new_baseline_file:
            body.append("Run the benchmark again on the last commit of this pull request.")
        elif self.drift:
            body.append("Your change or a change on main caused this difference.")
        body += [
            "",
            "The scores in BASELINE.json do not compare with new scores.",
            "Record a new baseline in this pull request. CI does not run the benchmark,",
            "so do these steps on your computer:",
            f"  1. Run: {CHECK_COMMAND}",
            "  2. Read benchmarks/reports/benchmark.html. Make sure that you accept the scores.",
            "     The benchmark compares later runs with them.",
            f"  3. Run: {BASELINE_COMMAND}",
            "     `check` prints the run id.",
            "  4. Commit benchmarks/BASELINE.json in this pull request.",
        ]
        if self.baseline_hits:
            changed = " or the ".join(dict.fromkeys(SETTING_WORDS[h.kind] for h in self.baseline_hits))
            body += ["", f"If you did not want to change the {changed}, revert the change."]
        body += ["", f"More information: {EVALS_URL}"]
        return CheckResult(headline, body=tuple(body), details=details, fails=True)


def _failed_hash(failed: tuple[Drift, ...], details: tuple[str, ...]) -> CheckResult:
    return CheckResult(
        "The baseline check could not calculate a hash, so it gives no result.",
        body=(
            "The baseline check calculates a hash of these parts of the assistant:",
            *(f"  - {drift.because}" for drift in failed),
            "",
            "The error is above in the log. Usually an import of the assistant code failed.",
            "Fix the error, then run the baseline check again.",
        ),
        details=details,
        fails=True,
    )


def _match(path: str, rules: tuple[tuple[str, str, str], ...]) -> tuple[str, str] | None:
    for pattern, kind, because in rules:
        if fnmatch.fnmatch(path, pattern) or fnmatch.fnmatch(path, f"{pattern}/*"):
            return kind, because
    return None


def report(
    changed: list[str],
    *,
    strict: bool,
    before: SourceReader | None = None,
    measure: Measure | None = None,
) -> int:
    """Print what a change means for the baseline and return an exit code."""
    from benchmarks import baseline as baseline_file

    record = baseline_file.read()
    found = analyze(changed, before=before)
    if record:
        found = replace(found, drift=compare_hashes(record.settings, (measure or current_hashes)()))
    has_new_baseline_file = any(path.endswith("BASELINE.json") for path in changed)
    baseline_name = f"{record.run_id} ({record.label})" if record else None
    result = found.explain(has_new_baseline_file=has_new_baseline_file, baseline_label=baseline_name)
    print(result.text())
    return 1 if strict and result.fails else 0


def current_hashes() -> dict[str, str | None]:
    """The hashes of this checkout. They import the assistant code, so they need its dependencies."""
    from benchmarks import provenance

    return provenance.hashes(on_failure=print_hash_failure)


def print_hash_failure(setting: str, error: Exception) -> None:
    print(f"The baseline check could not calculate the {setting} hash:", file=sys.stderr)
    traceback.print_exception(error, file=sys.stderr)


def compare_hashes(recorded: dict[str, str], current: dict[str, str | None]) -> tuple[Drift, ...]:
    """Find the hashes that are not equal to the baseline.

    A hash that failed, or that the baseline did not record, is not equal.
    """
    drift: list[Drift] = []
    for setting, because in HASHES:
        baseline = recorded.get(setting, NOT_RECORDED)
        value = current.get(setting)
        if value != baseline:
            drift.append(Drift(setting, baseline, value, because))
    return tuple(drift)


def analyze(
    changed: list[str],
    *,
    before: SourceReader | None = None,
    after: SourceReader | None = None,
) -> Impact:
    """Find the effect of the changed paths on the baseline.

    Without `before`, only the paths decide. With `before`, a Python file does
    not count if only its docstrings, comments or formatting change.
    """
    prefix = "src/AI/assistant/"
    hits: list[Hit] = []
    docs_only: list[str] = []
    for raw in changed:
        path = raw[len(prefix) :] if raw.startswith(prefix) else raw
        if not path or path.startswith("tests/"):
            continue
        if any(fnmatch.fnmatch(path, rule) for rule in IGNORED):
            continue
        needs_new_baseline = True
        found = _match(path, NEW_BASELINE_RULES)
        if not found:
            needs_new_baseline = False
            found = _match(path, ASSISTANT_RULES)
        if not found:
            continue
        if before and _is_docs_only_change(path, before, after or read_working_tree):
            docs_only.append(path)
            continue
        hits.append(Hit(path, found[0], found[1], needs_new_baseline=needs_new_baseline))
    return Impact(hits=tuple(hits), docs_only=tuple(docs_only))


def _is_docs_only_change(path: str, before: SourceReader, after: SourceReader) -> bool:
    if not path.endswith(".py"):
        return False
    old_source, new_source = before(path), after(path)
    if old_source is None or new_source is None:
        return False
    old_tree, new_tree = _code_without_docstrings(old_source), _code_without_docstrings(new_source)
    return old_tree is not None and old_tree == new_tree


def _code_without_docstrings(source: str) -> str | None:
    """Dump the AST of the source, without module and function docstrings.

    The dump has no comments, no formatting and no line numbers. The class
    docstrings stay, because pydantic copies them into the input schema of a tool.
    """
    try:
        tree = ast.parse(source)
    except SyntaxError:
        return None
    for node in ast.walk(tree):
        if isinstance(node, (ast.Module, ast.FunctionDef, ast.AsyncFunctionDef)) and ast.get_docstring(
            node, clean=False
        ):
            node.body = node.body[1:] or [ast.Pass()]
    return ast.dump(tree)


def read_working_tree(path: str) -> str | None:
    try:
        return (ASSISTANT_ROOT / path).read_text(encoding="utf-8")
    except OSError, UnicodeDecodeError:
        return None


def git_reader(against: str) -> SourceReader | None:
    """Read a file at the merge base of `against` and HEAD."""
    merge_base = _git("merge-base", against, "HEAD")
    if merge_base is None:
        return None
    return lambda path: _git("show", f"{merge_base}:./{path}", strip=False)


def _git(*args: str, strip: bool = True) -> str | None:
    try:
        out = subprocess.run(("git", *args), cwd=ASSISTANT_ROOT, capture_output=True, text=True, check=False)
    except OSError:
        return None
    if out.returncode != 0:
        return None
    return out.stdout.strip() if strip else out.stdout


def _main() -> int:
    """The CI entry point. The hashes import the assistant code, so CI installs the dependencies from uv.lock."""
    import argparse

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="*", help="changed paths, default stdin or a git diff")
    parser.add_argument("--against", default=DEFAULT_BASE_REF, help="the base ref of the change")
    parser.add_argument("--strict", action="store_true", help="fail when the change needs a new baseline")
    args = parser.parse_args()

    if args.paths:
        changed = args.paths
    elif not sys.stdin.isatty():
        changed = [line.strip() for line in sys.stdin if line.strip()]
    else:
        diff = subprocess.run(
            ("git", "diff", "--name-only", f"{args.against}...HEAD"),
            capture_output=True,
            text=True,
            check=False,
        )
        if diff.returncode != 0:
            print(
                "The baseline check could not find the changed files, so it gives no result:\n"
                + (diff.stderr.strip() or f"git diff {args.against}...HEAD failed"),
                file=sys.stderr,
            )
            return 1
        changed = [line for line in diff.stdout.splitlines() if line.strip()]
    return report(changed, strict=args.strict, before=git_reader(args.against))


if __name__ == "__main__":
    raise SystemExit(_main())
