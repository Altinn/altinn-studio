"""Run the benchmark of the assistant and compare the result with the baseline."""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import dataclass
from pathlib import Path

from shared.config.base_config import ROLE_MODEL_CONFIG_KEYS

from . import app_checks, build_check, impact, manifest, runstore
from .baseline import BASELINE_COMMAND
from .lf_api import LangfuseApi
from .provenance import BLOCKING_SETTINGS
from .rubric import build_rubric_from_dir

REPORTS_DIR = Path(__file__).parent / "reports"

SCORE_CONFIG_SPECS: dict[str, dict] = {
    **{name: {"dataType": "NUMERIC", "minValue": 0, "maxValue": 1} for name in app_checks.SCORE_NAMES},
    "bench_completed": {"dataType": "BOOLEAN"},
    "bench_built": {"dataType": "BOOLEAN"},
    "bench_pages": {"dataType": "BOOLEAN"},
    "bench_navigation": {"dataType": "BOOLEAN"},
    build_check.SCORE_NAME: {"dataType": "BOOLEAN"},
}


def run_description(run_description: str, role_models: dict[str, str]) -> str | None:
    """Fold the models into the description so a run can be identified later."""
    parts = [run_description] if run_description else []
    if role_models:
        parts.append(" ".join(f"{role}={model}" for role, model in sorted(role_models.items())))
    return " | ".join(parts) or None


def cmd_status(_: argparse.Namespace) -> None:
    """What evals exist, what state they are in, and what is missing."""
    from .status import prompt_state, render, survey, undeclared

    lf = LangfuseApi()
    print(render(survey(), undeclared(lf), prompt_state(lf)), end="")


def _write_report(report, judge_note, out: str | None) -> Path:
    from .report import judge_payload
    from .report_html import render

    destination = Path(out) if out else REPORTS_DIR / "benchmark.html"
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(render(report, judge_note=judge_note), encoding="utf-8")
    destination.with_suffix(".json").write_text(
        json.dumps(judge_payload(report), ensure_ascii=False, indent=2), encoding="utf-8"
    )
    return destination


def _print_summary(report) -> None:
    from .report import TALLY, VERDICT_WORDS

    counts = report.counts()
    if not report.uses_baseline_file and report.baseline:
        print(
            f"\nThis run is compared with {report.baseline.name!r}, not with the baseline. "
            "BASELINE.json does not change."
        )
    if report.is_blocked:
        print("\nCANNOT COMPARE: This run shows no score changes, because it cannot say what caused them.")
        for line in report.comparison.remedy:
            print(f"  {line}")
        return
    tally = [f"{counts[key]} {word}" for key, _style, word in TALLY if counts[key] or key in ("moved", "failing")]
    print("\nBehaviors: " + ", ".join(tally))
    short = report.short_of_full_marks()
    is_the_baseline = bool(report.baseline and report.baseline.name == report.current.name)
    if short and is_the_baseline:
        print(
            f"\n  This run is the baseline. {len(short)} behavior(s) are below 1.000. "
            "The benchmark compares later runs with these scores:"
        )
        for view in short:
            print(f"    {view.current:.3f}  {view.behavior.id:34} {view.reading(view.current, view.scored_count)}")
    elif short:
        moved = report.moved_in_this_run()
        fresh = [v for v in short if v.behavior.id in moved]
        standing = [v for v in short if v.behavior.id not in moved]
        if fresh:
            print(f"\n  {len(fresh)} of these changed in this run:")
            for view in fresh:
                print(f"    {view.current:.3f}  {view.behavior.id:34} {view.reading(view.current, view.scored_count)}")
        if standing:
            print(f"\n  {len(standing)} had the same score before this run, so this change did not cause them:")
            for view in standing:
                print(f"    {view.current:.3f}  {view.behavior.id:34} {view.reading(view.current, view.scored_count)}")
    if counts["no-score"]:
        print(
            f"  WARNING: {counts['no-score']} behavior(s) ran but got no score. "
            "The evaluator name in manifest.py does not match a score that the code writes."
        )
    unattributable = report.unattributable()
    unattributable_ids = {view.behavior.id for view in unattributable}
    for view in report.open_work():
        delta = f"{view.delta:+.3f}" if view.delta is not None else "      "
        note = "  (its model did not change)" if view.behavior.id in unattributable_ids else ""
        print(f"  {delta}  {view.behavior.id:40} {VERDICT_WORDS.get(view.verdict, view.verdict)}{note}")
    if unattributable:
        print(
            f"\n  {len(unattributable)} of the above changed while their model stayed the same. "
            "The cause is noise or a code change."
        )
    _print_next_step(report)


def _print_next_step(report) -> None:
    """What to do with the result, because a green run is not self-explanatory."""
    holes = runstore.incomplete(report.current)
    blocking = [v for v in report.behaviors if v.verdict in ("regressed", "failing", "no-score")]
    print()
    if holes:
        print(
            f"INCOMPLETE RUN: {len(holes)} tested behavior(s) got no score, so this run "
            "cannot be the baseline. Run the full check with --include-e2e."
        )
        return
    if blocking:
        print(f"NOT READY: {len(blocking)} behavior(s) regressed, fail or got no score.")
        print("  The report has a prompt for each one. Fix them, then run the check again.")
        return
    make_baseline = BASELINE_COMMAND.replace("<run id>", report.current.name)
    if report.baseline is None:
        print("NO BASELINE: There is no run to compare with.")
        print("  If this run shows what main does today, make it the baseline:")
        print(f"  {make_baseline}")
        return
    print("NO REGRESSIONS: No score is worse than in the baseline.")
    print("  The scores support this change, but they do not prove it. In the report, read")
    print("  what each eval cannot see, and the behaviors that no eval tests.")
    print("  If you merge this change, make this run the baseline and commit BASELINE.json:")
    print(f"  {make_baseline}")


def cmd_check(args: argparse.Namespace) -> None:
    """Run the evals of the tested behaviors on the working tree, and compare the scores."""
    import asyncio

    from . import check as checker
    from . import quiet
    from .report import build, judge_payload, review

    quiet.apply()

    label = args.label or "working tree"
    changed_settings = tuple(args.changed_settings or ())
    only = tuple(args.only or ())

    planned = checker.evals_to_run(include_slow=args.include_e2e, only=only)
    if not planned:
        sys.exit("Nothing to run. Every claimed eval was filtered out.")
    print(f"Running {len(planned)} eval(s) for {len(manifest.tested())} tested behaviors, as {label!r}\n")

    name = runstore.new_name(label)
    agent_models = checker.agent_models_for(planned)
    run = checker.run(
        name=name,
        label=label,
        changed_settings=changed_settings,
        include_slow=args.include_e2e,
        only=only,
        agent_models=agent_models,
        run_eval=checker.langfuse_runner(args, run_id=name, label=label, agent_models=agent_models),
    )
    path = runstore.save(run)
    print(f"\nSaved {path}")
    print(f"Run id: {name}")

    report = build(current=run, baseline_run=args.baseline)
    note = None
    if not args.no_review and not report.is_blocked:
        from .report import judge_model

        model = args.judge_model or judge_model()
        print(f"Asking {model} to review the evidence...")
        note = asyncio.run(review(judge_payload(report), model))

    if note:
        runstore.attach_judge_note(run, note)
    _print_summary(report)
    destination = _write_report(report, note, args.out)
    print(f"\nReport: file://{destination.resolve()}")


def cmd_report(args: argparse.Namespace) -> None:
    """Re-render the page from the run store, running nothing."""
    from .report import build

    report = build(baseline_run=args.baseline)
    _print_summary(report)
    print(f"\nReport: file://{_write_report(report, report.current.judge_note, args.out).resolve()}")


def cmd_runs(_: argparse.Namespace) -> None:
    """Every run on disk, newest first, with the baseline marked."""

    from . import baseline as baseline_file

    record = baseline_file.read()
    runs = runstore.all_runs()
    if not runs:
        print("No runs on this computer. `check` makes the first one.")
    for run in runs:
        mark = "baseline" if record and run.name == record.run_id else "        "
        scored = len(run.scored)
        print(f"{mark}  {run.name}  {scored:2} scored  {run.provenance.code}  {run.label}")
    if record:
        here = any(r.name == record.run_id for r in runs)
        where = "on this computer" if here else "only in Langfuse"
        print(f"\nbaseline: {record.run_id} ({where})")
        print(f"  {record.why}")
    else:
        print("\nNo baseline. `baseline --list` shows the runs in Langfuse.")


def cmd_baseline(args: argparse.Namespace) -> None:
    """Make a run the baseline, by writing BASELINE.json."""
    from . import remote

    if args.list:
        known = remote.run_ids()
        if not known:
            print("Langfuse has no runs with a run id yet.")
            return
        for run_id, entry in list(known.items())[:20]:
            print(f"  {run_id}  {len(entry['datasets']):2} datasets  {entry['label']}")
        return

    if not args.run:
        sys.exit("Give a run id, or use --list to see the runs in Langfuse.")
    path = runstore.set_baseline(args.run, why=args.why, force=args.force)
    run = runstore.baseline()
    assert run is not None
    print(f"The baseline is now {run.name} ({run.label}, {run.provenance.code}).")
    print(f"Wrote {path}.")
    print("Commit it in your pull request, so that a reviewer sees the new baseline.")


def cmd_ensure_configs(_: argparse.Namespace) -> None:
    lf = LangfuseApi()
    existing = lf.score_configs_by_name()
    for name, spec in SCORE_CONFIG_SPECS.items():
        if name in existing:
            print(f"exists: {name}")
            continue
        lf.create_score_config(
            name=name,
            data_type=spec["dataType"],
            **{k: v for k, v in spec.items() if k != "dataType"},
        )
        print(f"created: {name} ({spec['dataType']})")


def cmd_rubric(args: argparse.Namespace) -> None:
    rubric = build_rubric_from_dir(Path(args.from_app))
    print(json.dumps(rubric, ensure_ascii=False, indent=2))


def cmd_fetch(args: argparse.Namespace) -> None:
    """Rebuild a run from Langfuse into the local cache."""
    from . import remote

    if args.list or not args.run_id:
        known = remote.run_ids()
        if not known:
            print("Langfuse has no runs with a run id yet.")
            return
        for run_id, entry in list(known.items())[:20]:
            print(f"  {run_id}  {len(entry['datasets']):2} datasets  {entry['label']}")
        return
    path = runstore.RUNS_DIR / f"{args.run_id}.json"
    if path.exists() and not args.overwrite:
        print(f"already saved: {path}")
        _fetch_summary(runstore.load(args.run_id))
        print("  pass --overwrite to replace it with what Langfuse holds now")
        return
    try:
        run = remote.fetch(args.run_id)
    except LookupError as missing:
        sys.exit(str(missing))
    print(f"saved {runstore.save(run, overwrite=args.overwrite)}")
    _fetch_summary(run)


def _fetch_summary(run: runstore.Run) -> None:
    holes = runstore.incomplete(run)
    print(f"  {len(run.scored)} behaviors with a score" + (f", {len(holes)} without" if holes else ""))


def cmd_impact(args: argparse.Namespace) -> None:
    """Find out if a change needs a new baseline, from a git diff."""
    import subprocess

    changed = list(args.paths)
    if not changed:
        diff = subprocess.run(
            ("git", "diff", "--name-only", f"{args.against}...HEAD"),
            capture_output=True,
            text=True,
            check=False,
        )
        if diff.returncode != 0:
            sys.exit(f"git diff against {args.against!r} failed: {diff.stderr.strip()}")
        changed = [line for line in diff.stdout.splitlines() if line.strip()]
        if not changed:
            status = subprocess.run(("git", "status", "--porcelain"), capture_output=True, text=True, check=False)
            changed = [line[3:] for line in status.stdout.splitlines() if line.strip()]
    sys.exit(impact.report(changed, strict=args.strict, before=impact.git_reader(args.against)))


def cmd_behaviors(args: argparse.Namespace) -> None:
    """What the assistant must do, and which eval tests each behavior."""
    from . import manifest

    if args.prompt:
        behavior = manifest.by_id(args.prompt)
        print(behavior.agent_prompt(("run the harness to fill this in",)))
        return

    for component in manifest.COMPONENTS:
        behaviors = manifest.behaviors_of(component.id)
        held = sum(1 for b in behaviors if b.is_tested)
        print(f"\n{component.name}  ({held}/{len(behaviors)} tested)  {component.where}")
        print(f"  {component.does}")
        for behavior in behaviors:
            mark = "tested    " if behavior.is_tested else "NOT TESTED"
            held_by = f"{behavior.eval} · {behavior.evaluator}" if behavior.is_tested else behavior.fix.title
            print(f"    {mark}  {behavior.text}")
            print(f"                {held_by}")

    counts = manifest.coverage()
    print(
        f"\n{counts['behaviors']} behaviors across {counts['components']} components: "
        f"{counts['tested']} tested, {counts['gaps']} not tested."
    )
    if counts["judged"]:
        judged = ", ".join(b.id for b in manifest.judged())
        print(f"{counts['judged']} get a score from a judge model, and compare only with the same judge: {judged}")
    unclaimed = manifest.evals_with_no_behavior()
    if unclaimed:
        print(f"{len(unclaimed)} evals test no behavior in manifest.py: {', '.join(unclaimed)}")


@dataclass(frozen=True)
class Entry:
    """One command, described once for both the menu and `--help`."""

    name: str
    does: str
    when: str
    needs_input: str = ""


CATALOGUE = (
    Entry(
        "check",
        "Run the evals of all tested behaviors and compare the scores with the baseline",
        "after you change a model, a prompt, a tool schema or the assistant code",
    ),
    Entry(
        "report",
        "Make the report again from the runs on this computer",
        "to see the last result again, without model calls",
    ),
    Entry(
        "runs",
        "List the runs on this computer, and show which one is the baseline",
        "to find a run id, or to see if the baseline is on this computer",
    ),
    Entry(
        "baseline",
        "Make a run the baseline, which the benchmark compares later runs with",
        "when you merge a change and its scores are the new standard",
        needs_input="a run id and a reason",
    ),
    Entry(
        "behaviors",
        "Show what the assistant must do, and which eval tests each behavior",
        "to see what is not tested, or to copy the prompt for one behavior",
    ),
    Entry(
        "fetch",
        "Copy a run from Langfuse to this computer",
        "when a run is in Langfuse but not on this computer",
        needs_input="a run id",
    ),
    Entry(
        "impact",
        "Find out if your change needs a new baseline",
        "before you push, because CI does the same check",
    ),
    Entry(
        "status",
        "Compare the datasets and prompts in the repository with Langfuse",
        "when a dataset or a prompt in Langfuse looks different",
    ),
    Entry(
        "ensure-configs",
        "Make the Langfuse score configs that the evaluators write to",
        "one time, when you set up a new Langfuse project",
    ),
    Entry(
        "rubric",
        "Show the structural rubric of a correct app, to copy into an end-to-end item",
        "when you add an end-to-end item",
        needs_input="a path to an app clone",
    ),
)


def _describe(name: str) -> str:
    return next(e.does for e in CATALOGUE if e.name == name)


def menu() -> int:
    """The command list, with what each does and when it is run."""
    print()
    print("  The benchmark of the assistant. `check` runs the evals on your working tree")
    print("  and compares the scores with the baseline.")
    print()
    width = max(len(e.name) for e in CATALOGUE)
    for index, entry in enumerate(CATALOGUE, 1):
        print(f"  {index}  {entry.name:<{width}}  {entry.does}")
        print(f"     {'':<{width}}  when: {entry.when}")
        if entry.needs_input:
            print(f"     {'':<{width}}  needs: {entry.needs_input}")
        print()
    print("  Full options for any of them: python -m benchmarks.runner <name> --help")
    print()

    if not sys.stdin.isatty():
        return 0

    try:
        choice = input("  Number, name, or blank to quit: ").strip()
    except EOFError, KeyboardInterrupt:
        print()
        return 0
    if not choice:
        return 0

    entry = None
    if choice.isdigit() and 1 <= int(choice) <= len(CATALOGUE):
        entry = CATALOGUE[int(choice) - 1]
    else:
        entry = next((e for e in CATALOGUE if e.name == choice), None)
    if entry is None:
        print(f"  {choice!r} is not one of them.")
        return 1

    extra = _ask_for(entry)
    if extra is None:
        return 1
    argv = [entry.name, *extra]
    print(f"\n  $ python -m benchmarks.runner {' '.join(argv)}\n")
    return _dispatch(argv)


def _ask_for(entry: Entry) -> list[str] | None:
    """The one or two things a command cannot default, asked for by name."""
    if not entry.needs_input:
        return []
    if entry.name == "baseline":
        runs = runstore.all_runs()
        if not runs:
            print("  No runs on this machine yet. Run `check` first.")
            return None
        for index, run in enumerate(runs[:10], 1):
            print(f"    {index}  {run.name}  {run.label}")
        picked = input("  Which run: ").strip()
        if not picked:
            return None
        name = runs[int(picked) - 1].name if picked.isdigit() and 1 <= int(picked) <= len(runs) else picked
        why = input("  Why is this the baseline: ").strip()
        if not why:
            print("  A baseline must have a reason.")
            return None
        return [name, "--why", why]
    if entry.name == "rubric":
        path = input("  Path to the app clone: ").strip()
        return ["--from-app", path] if path else None
    return []


def _dispatch(argv: list[str]) -> int:
    args = _parser().parse_args(argv)
    try:
        args.func(args)
    except SystemExit as exit_code:
        code = exit_code.code
        if isinstance(code, str):
            print(code, file=sys.stderr)
            return 1
        return int(code or 0)
    return 0


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description=__doc__,
        epilog="Run with no arguments for the list, with what each does and when.",
    )
    sub = parser.add_subparsers(dest="command", metavar="<command>")

    sub.add_parser("ensure-configs", help=_describe("ensure-configs")).set_defaults(func=cmd_ensure_configs)

    behaviors_parser = sub.add_parser("behaviors", help=_describe("behaviors"))
    behaviors_parser.add_argument("--prompt", help="behavior id, print its agent prompt")
    behaviors_parser.set_defaults(func=cmd_behaviors)

    rubric_parser = sub.add_parser("rubric", help=_describe("rubric"))
    rubric_parser.add_argument("--from-app", required=True, help="path to a golden app clone")
    rubric_parser.set_defaults(func=cmd_rubric)

    sub.add_parser("status", help=_describe("status")).set_defaults(func=cmd_status)

    fetch_parser = sub.add_parser("fetch", help=_describe("fetch"))
    fetch_parser.add_argument("run_id", nargs="?", help="a run id from Langfuse")
    fetch_parser.add_argument("--list", action="store_true", help="list the runs in Langfuse")
    fetch_parser.add_argument("--overwrite", action="store_true", help="replace a run already in the local cache")
    fetch_parser.set_defaults(func=cmd_fetch)

    impact_parser = sub.add_parser("impact", help=_describe("impact"))
    impact_parser.add_argument("paths", nargs="*", help="changed paths, default a git diff")
    impact_parser.add_argument("--against", default=impact.DEFAULT_BASE_REF, help="the base ref")
    impact_parser.add_argument("--strict", action="store_true", help="fail when the change needs a new baseline")
    impact_parser.set_defaults(func=cmd_impact)

    check_parser = sub.add_parser("check", help=_describe("check"))
    check_parser.add_argument("--label", help="what this run is, e.g. 'new loop prompt'")
    check_parser.add_argument(
        "--changed",
        action="append",
        dest="changed_settings",
        choices=BLOCKING_SETTINGS,
        metavar="SETTING",
        help="a setting that you changed on purpose, so the comparison continues: " + ", ".join(BLOCKING_SETTINGS),
    )
    check_parser.add_argument("--only", action="append", help="limit to one eval, repeatable")
    check_parser.add_argument("--include-e2e", action="store_true", help="also run the slow builds")
    check_parser.add_argument("--no-review", action="store_true")
    check_parser.add_argument("--judge-model", default=None)
    check_parser.add_argument(
        "--baseline",
        help="compare with this run, not with the baseline, for an A/B test",
    )
    check_parser.add_argument("--out")
    check_parser.add_argument("--max-concurrency", type=int, default=5)
    check_parser.add_argument("--role", default="actor", choices=tuple(ROLE_MODEL_CONFIG_KEYS))
    check_parser.add_argument("--max-tokens", type=int, default=None)
    check_parser.add_argument("--assets-dir", help="where the e2e PDFs live, default benchmarks/assets")
    check_parser.add_argument("--run-name", help="the Langfuse run name for an e2e build")
    check_parser.set_defaults(func=cmd_check)

    report_parser = sub.add_parser("report", help=_describe("report"))
    report_parser.add_argument(
        "--baseline",
        help="compare with this run, not with the baseline, for an A/B test",
    )
    report_parser.add_argument("--out")
    report_parser.set_defaults(func=cmd_report)

    sub.add_parser("runs", help=_describe("runs")).set_defaults(func=cmd_runs)

    baseline_parser = sub.add_parser("baseline", help=_describe("baseline"))
    baseline_parser.add_argument("run", nargs="?", help="a run id, on this computer or in Langfuse")
    baseline_parser.add_argument("--list", action="store_true", help="list the runs in Langfuse")
    baseline_parser.add_argument("--why", default="", help="why this run is the baseline, kept in BASELINE.json")
    baseline_parser.add_argument("--force", action="store_true", help="use a run that has no score for some behaviors")
    baseline_parser.set_defaults(func=cmd_baseline)

    return parser


def main() -> None:
    if len(sys.argv) == 1:
        raise SystemExit(menu())
    args = _parser().parse_args()
    args.func(args)


if __name__ == "__main__":
    main()
