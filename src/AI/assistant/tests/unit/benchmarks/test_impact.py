"""Find out if a change needs a new benchmark baseline."""

from __future__ import annotations

import json
from dataclasses import replace
from pathlib import Path

import pytest

from benchmarks import impact

from .conftest import internal_words_in

ASSISTANT_ROOT = Path(__file__).resolve().parents[3]

STEPS = """\
The scores in BASELINE.json do not compare with new scores.
Record a new baseline in this pull request. CI does not run the benchmark,
so do these steps on your computer:
  1. Run: python -m benchmarks.runner check --include-e2e --label "<your change>"
  2. Read benchmarks/reports/benchmark.html. Make sure that you accept the scores.
     The benchmark compares later runs with them.
  3. Run: python -m benchmarks.runner baseline <run id> --why "<reason>"
     `check` prints the run id.
  4. Commit benchmarks/BASELINE.json in this pull request."""

MORE = f"More information: {impact.EVALS_URL}"

RECORDED = {"system_prompt": "aaaaaaaaaaaa", "tools": "bbbbbbbbbbbb"}


def _result(changed=(), current=None, baseline=None) -> impact.CheckResult:
    """The result for the changed paths, with BASELINE.json hashes RECORDED and these current hashes."""
    found = replace(
        impact.analyze(list(changed)),
        drift=impact.compare_hashes(RECORDED, {**RECORDED, **(current or {})}),
    )
    return found.explain(has_new_baseline_file="benchmarks/BASELINE.json" in changed, baseline_label=baseline)


@pytest.fixture(autouse=True)
def _hashes_match_the_baseline(monkeypatch):
    """The path tests get the hashes in BASELINE.json, so the real hashes have no effect on them."""
    from benchmarks import baseline

    record = baseline.read()
    recorded = record.settings if record else {}
    monkeypatch.setattr(
        impact, "current_hashes", lambda: {setting: recorded.get(setting) for setting, _ in impact.HASHES}
    )


@pytest.mark.parametrize("path", ["datasets/gates_scope.jsonl", "assets/form.pdf", "assets/form.html"])
def test_a_change_to_the_test_data_needs_a_new_baseline(path):
    found = impact.analyze([f"benchmarks/{path}"])
    assert found.needs_new_baseline
    assert found.kinds == ("dataset",)
    result = found.explain()
    assert result.fails
    assert "do not compare" in "\n".join(result.body)


def test_a_change_to_the_scoring_code_needs_a_new_baseline():
    for path in (
        "benchmarks/decisions.py",
        "benchmarks/planner.py",
        "benchmarks/generation.py",
        "benchmarks/evaluators.py",
        "benchmarks/outputs.py",
        "benchmarks/build_check.py",
    ):
        found = impact.analyze([path])
        assert found.needs_new_baseline, path
        assert found.kinds == ("evaluators",), path


def test_a_change_to_the_agent_loop_needs_a_run_but_no_new_baseline():
    found = impact.analyze(["agents/core/loop.py"])
    assert found.needs_check
    assert not found.needs_new_baseline
    result = found.explain()
    assert not result.fails
    assert result.headline == "This change needs no new baseline."
    assert "  - the agent loop or a model adapter (1 file)" in result.body


def test_a_change_to_the_models_needs_a_run_but_no_new_baseline():
    found = impact.analyze(["shared/config/base_config.py"])
    assert found.needs_check
    assert not found.needs_new_baseline


def test_the_manifest_needs_a_run_but_no_new_baseline():
    """A new behavior in the manifest does not change how the benchmark gives scores."""
    found = impact.analyze(["benchmarks/manifest.py"])
    assert found.needs_check
    assert not found.needs_new_baseline


def test_an_unrelated_change_needs_nothing():
    found = impact.analyze(["README.md", "charts/values.yaml", "src/Designer/frontend/x.tsx"])
    assert not found.needs_check
    assert not found.needs_new_baseline
    assert found.explain().headline == "This change needs no new baseline and no benchmark run."


def test_a_change_to_the_tests_needs_nothing():
    """The tests do not change a score."""
    found = impact.analyze(["tests/unit/benchmarks/test_report.py"])
    assert not found.needs_check


def test_repo_relative_and_assistant_relative_paths_both_work():
    """`git diff --name-only` gives repo-relative paths, and the check uses them as they are."""
    a = impact.analyze(["src/AI/assistant/benchmarks/datasets/gates_scope.jsonl"])
    b = impact.analyze(["benchmarks/datasets/gates_scope.jsonl"])
    assert a.kinds == b.kinds == ("dataset",)


def test_both_kinds_of_change_are_reported():
    found = impact.analyze(["benchmarks/datasets/x.jsonl", "agents/core/loop.py"])
    assert found.needs_new_baseline
    assert found.baseline_hits and found.assistant_hits


def test_the_check_says_one_thing_about_the_baseline(capsys):
    """An earlier version said that the baseline was out of date and that the change had a new one."""
    impact.report(
        ["src/AI/assistant/benchmarks/decisions.py", "src/AI/assistant/benchmarks/BASELINE.json"], strict=True
    )
    said = capsys.readouterr().out

    assert "This change needs a new baseline, and it has one." in said
    assert "do not compare" not in said


def test_without_a_new_baseline_it_fails(capsys):
    code = impact.report(["src/AI/assistant/benchmarks/decisions.py"], strict=True)
    said = capsys.readouterr().out

    assert code == 1
    assert "do not compare" in said
    assert "and it has one" not in said


class TestTheHashesDecideForThePromptAndTheTools:
    """A path rule cannot know which files change the system prompt or the tools. The hashes can."""

    @pytest.fixture(autouse=True)
    def _record(self, monkeypatch):
        from benchmarks import baseline

        record = baseline.BaselineRecord(
            run_id="check-1", label="check-1", recorded_at="", why="a test", settings=dict(RECORDED)
        )
        monkeypatch.setattr(baseline, "read", lambda **_kwargs: record)

    def _report(self, capsys, current, changed=()):
        code = impact.report(list(changed), strict=True, measure=lambda: current)
        return code, capsys.readouterr().out

    def test_equal_hashes_need_nothing(self, capsys):
        code, said = self._report(capsys, dict(RECORDED))
        assert code == 0
        assert "no new baseline and no benchmark run" in said

    def test_a_different_hash_fails_also_without_a_path_rule(self, capsys):
        """No path rule matches `agentic_loop_node.py`, but this file sets the tools of the assistant."""
        code, said = self._report(
            capsys,
            {**RECORDED, "tools": "cccccccccccc"},
            ["src/AI/assistant/agents/graph/nodes/agentic_loop_node.py"],
        )
        assert code == 1
        assert "tools  bbbbbbbbbbbb  cccccccccccc" in said
        assert "system_prompt" not in said
        assert "BASELINE.json is out of date." in said
        assert "Your change or a change on main caused this difference." in said

    def test_a_failed_hash_fails(self, capsys):
        """If a dependency is broken, the check must fail. It must not pass."""
        code, said = self._report(capsys, {**RECORDED, "system_prompt": None})
        assert code == 1
        assert "system_prompt  aaaaaaaaaaaa  failed" in said
        assert "The error is above in the log" in said
        assert "runner baseline" not in said, "a new baseline does not fix a failed hash"

    def test_a_hash_that_the_baseline_did_not_record_is_not_equal(self):
        """`runner check` also stops when one of the runs did not record a setting."""
        drift = impact.compare_hashes(
            {"system_prompt": impact.NOT_RECORDED, "tools": "b"}, {"system_prompt": "a", "tools": "b"}
        )
        assert [d.setting for d in drift] == ["system_prompt"]

    def test_a_new_baseline_from_other_code_still_fails(self, capsys):
        code, said = self._report(
            capsys, {**RECORDED, "tools": "cccccccccccc"}, ["src/AI/assistant/benchmarks/BASELINE.json"]
        )
        assert code == 1
        assert "The new BASELINE.json is not from this code." in said
        assert "Run the benchmark again on the last commit of this pull request." in said
        assert "and it has one" not in said

    def test_a_new_baseline_from_this_code_passes(self, capsys):
        code, _said = self._report(
            capsys, dict(RECORDED), ["src/AI/assistant/benchmarks/BASELINE.json", "benchmarks/datasets/x.jsonl"]
        )
        assert code == 0

    def test_without_a_baseline_the_check_compares_no_hash(self, monkeypatch, capsys):
        from benchmarks import baseline

        monkeypatch.setattr(baseline, "read", lambda **_kwargs: None)
        code, _said = self._report(capsys, {"system_prompt": None, "tools": None})
        assert code == 0

    def test_the_check_compares_the_hashes_that_a_run_records(self):
        from benchmarks.provenance import BLOCKING_SETTINGS, hashes

        measured = hashes()
        assert set(measured) == {setting for setting, _because in impact.HASHES}
        assert set(measured) <= set(BLOCKING_SETTINGS)
        assert None not in measured.values(), "a hash fails in the test environment, so it also fails in CI"


def test_every_rule_matches_a_file_that_exists():
    """A rule for a path that is gone stops working, and nothing tells you."""
    import fnmatch

    tracked = [
        str(path.relative_to(ASSISTANT_ROOT))
        for path in ASSISTANT_ROOT.rglob("*")
        if path.is_file() and "__pycache__" not in path.parts
    ]
    for pattern, _kind, _because in impact.NEW_BASELINE_RULES + impact.ASSISTANT_RULES:
        matched = any(fnmatch.fnmatch(path, pattern) for path in tracked)
        assert matched, f"{pattern} matches no file in the repo"


def test_a_new_baseline_rule_names_a_setting_that_stops_a_comparison():
    """If a comparison does not stop for a setting, a new baseline for it has no effect."""
    from benchmarks.provenance import BLOCKING_SETTINGS, SETTING_WORDS

    for _pattern, kind, _because in impact.NEW_BASELINE_RULES:
        assert kind in BLOCKING_SETTINGS, kind
        assert kind in SETTING_WORDS, kind


def test_every_rule_says_why_in_words_a_reviewer_can_use():
    for _pattern, _kind, because in impact.NEW_BASELINE_RULES + impact.ASSISTANT_RULES:
        assert len(because) > 20, because
        assert not because.endswith("."), "the reason is a clause, not a sentence"


class TestTheFullOutput:
    """The complete text that a developer reads in the log, for each result."""

    def _output(self, changed=(), current=None):
        return _result(changed, current, baseline="check-1 (a label)").text() + "\n"

    def test_no_change(self):
        assert self._output() == (
            "This change needs no new baseline and no benchmark run.\n\nDetails:\n  Baseline: check-1 (a label)\n"
        )

    def test_a_change_to_the_assistant(self):
        assert self._output(("agents/core/loop.py", "agents/core/llm.py", "shared/config/base_config.py")) == (
            """\
This change needs no new baseline.

This change affects the assistant, so the scores can change:
  - the agent loop or a model adapter (2 files)
  - which model each role uses, and its settings (1 file)

Before you merge, run the benchmark and compare the result with the baseline:
  python -m benchmarks.runner check --include-e2e --label "<your change>"

Details:
  Baseline: check-1 (a label)
  Changed files that affect the assistant:
    agents/core/loop.py
    agents/core/llm.py
    shared/config/base_config.py
"""
        )

    def test_a_change_that_needs_a_new_baseline(self):
        assert self._output(("benchmarks/datasets/gates_scope.jsonl", "benchmarks/outputs.py")) == (
            f"""\
This change needs a new baseline.

This change affects how the benchmark gives scores:
  - benchmarks/datasets/gates_scope.jsonl (test data): the items that each score comes from
  - benchmarks/outputs.py (scoring code): which differences in an output count as a change

{STEPS}

If you did not want to change the test data or the scoring code, revert the change.

{MORE}

Details:
  Baseline: check-1 (a label)
"""
        )

    def test_a_change_with_its_new_baseline(self):
        assert self._output(("benchmarks/datasets/gates_scope.jsonl", "benchmarks/BASELINE.json")) == (
            """\
This change needs a new baseline, and it has one.

This change affects how the benchmark gives scores:
  - benchmarks/datasets/gates_scope.jsonl (test data): the items that each score comes from

BASELINE.json also changes, so later runs compare with it.

Details:
  Baseline: check-1 (a label)
"""
        )

    def test_a_baseline_that_is_out_of_date(self):
        """The pull request or main changed the tools, and no path rule matched."""
        assert self._output(("agents/graph/nodes/agentic_loop_node.py",), {"tools": "cccccccccccc"}) == (
            f"""\
BASELINE.json is out of date.

These parts of the assistant are different from the run in BASELINE.json:
  - the tool schemas and the skill text of the assistant
Your change or a change on main caused this difference.

{STEPS}

{MORE}

Details:
  Baseline: check-1 (a label)
  Hashes, in the baseline and in this change:
    tools  bbbbbbbbbbbb  cccccccccccc
"""
        )

    def test_a_new_baseline_from_other_code(self):
        assert self._output(("benchmarks/BASELINE.json",), {"tools": "cccccccccccc"}) == (
            f"""\
The new BASELINE.json is not from this code.

These parts of the assistant are different from the run in BASELINE.json:
  - the tool schemas and the skill text of the assistant
Run the benchmark again on the last commit of this pull request.

{STEPS}

{MORE}

Details:
  Baseline: check-1 (a label)
  Hashes, in the baseline and in this change:
    tools  bbbbbbbbbbbb  cccccccccccc
"""
        )

    def test_a_failed_hash(self):
        assert self._output(current={"system_prompt": None}) == (
            """\
The baseline check could not calculate a hash, so it gives no result.

The baseline check calculates a hash of these parts of the assistant:
  - the system prompt of the assistant, with the skill list, for each app version and session mode

The error is above in the log. Usually an import of the assistant code failed.
Fix the error, then run the baseline check again.

Details:
  Baseline: check-1 (a label)
  Hashes, in the baseline and in this change:
    system_prompt  aaaaaaaaaaaa  failed
"""
        )


class TestTheFailureTellsYouWhatToDo:
    """CI shows only a job log, so the text must give all the steps."""

    @pytest.fixture(autouse=True)
    def _only_the_paths_decide(self, monkeypatch):
        """The paths did not change in this checkout, so a source comparison finds no change."""
        monkeypatch.setattr(impact, "git_reader", lambda _against: None)

    def _run_impact(self, paths, strict=True):
        import argparse
        import contextlib
        import io

        from benchmarks import runner

        args = argparse.Namespace(paths=paths, against="origin/main", strict=strict)
        out = io.StringIO()
        code = 0
        with contextlib.redirect_stdout(out):
            try:
                runner.cmd_impact(args)
            except SystemExit as exit_code:
                code = exit_code.code or 0
        return code, out.getvalue()

    def test_a_change_to_the_test_data_without_a_new_baseline_fails(self):
        code, text = self._run_impact(["benchmarks/datasets/gates_scope.jsonl"])
        assert code == 1
        assert "This change needs a new baseline" in text

    def test_the_failure_gives_the_commands(self):
        _code, text = self._run_impact(["benchmarks/datasets/gates_scope.jsonl"])
        assert "runner check --include-e2e --label" in text, "a run without the end-to-end evals cannot be a baseline"
        assert "runner baseline <run id> --why" in text
        assert "Commit benchmarks/BASELINE.json" in text
        assert "benchmarks/reports/benchmark.html" in text, "the developer must read the report"

    def test_the_failure_gives_the_other_answer(self):
        """Sometimes the correct fix is to keep the scoring code as it was."""
        _code, text = self._run_impact(["benchmarks/outputs.py"])
        assert "If you did not want to change the scoring code, revert the change." in text

    def test_a_change_with_a_new_baseline_passes(self):
        code, text = self._run_impact(["benchmarks/datasets/gates_scope.jsonl", "benchmarks/BASELINE.json"])
        assert code == 0
        assert "and it has one" in text

    def test_a_change_to_the_assistant_passes(self):
        code, _text = self._run_impact(["agents/core/loop.py"])
        assert code == 0

    def test_without_strict_it_reports_and_does_not_fail(self):
        """A developer can run the check before a push, and the command does not fail."""
        code, text = self._run_impact(["benchmarks/datasets/gates_scope.jsonl"], strict=False)
        assert code == 0
        assert "This change needs a new baseline" in text


class TestTheWords:
    """A developer who does not know the benchmark must understand the result."""

    @pytest.mark.parametrize(
        ("changed", "current"),
        [
            ((), {}),
            (("agents/core/loop.py", "benchmarks/manifest.py"), {}),
            (("benchmarks/datasets/x.jsonl", "benchmarks/evaluators.py", "agents/prompts/x.md"), {"tools": "c"}),
            (("benchmarks/datasets/x.jsonl", "benchmarks/BASELINE.json"), {}),
            (("benchmarks/BASELINE.json",), {"tools": "c"}),
            ((), {"system_prompt": None}),
        ],
    )
    def test_the_check_uses_no_internal_words(self, changed, current):
        text = _result(changed, current).text()
        assert internal_words_in(text, extra=("actor",)) == [], text


class TestTheEntryPoints:
    """CI and `runner impact` call the same report."""

    def test_the_module_is_runnable_as_a_script(self):
        assert hasattr(impact, "report")
        assert hasattr(impact, "_main")

    def test_the_runner_and_the_check_share_one_report(self):
        """If there are two copies of this text, they become different, and the tests cover only one."""
        source = (ASSISTANT_ROOT / "benchmarks" / "runner.py").read_text()
        assert "impact.report(" in source
        assert "This change needs a new baseline" not in source


class TestTheCommandCatalogue:
    """One declaration feeds the menu and `--help`, so they cannot drift apart."""

    def test_every_command_is_described_once(self):
        from benchmarks import runner

        names = [e.name for e in runner.CATALOGUE]
        assert len(names) == len(set(names))
        for entry in runner.CATALOGUE:
            assert entry.does and not entry.does.endswith("."), entry.name
            assert entry.when and not entry.when.endswith("."), entry.name

    def test_the_parser_and_the_catalogue_cover_the_same_commands(self):
        from benchmarks import runner

        parser = runner._parser()
        actions = [a for a in parser._actions if a.__class__.__name__ == "_SubParsersAction"]
        assert actions, "the parser has no subcommands"
        assert actions[0].choices is not None
        assert set(actions[0].choices) == {e.name for e in runner.CATALOGUE}

    def test_help_text_comes_from_the_catalogue(self):
        from benchmarks import runner

        for entry in runner.CATALOGUE:
            assert runner._describe(entry.name) == entry.does

    def test_the_menu_does_not_block_when_stdin_is_not_a_terminal(self, monkeypatch, capsys):
        """CI and pipes must get the list and an exit, never a prompt that waits."""
        from benchmarks import runner

        monkeypatch.setattr("sys.stdin.isatty", lambda: False)
        monkeypatch.setattr("builtins.input", lambda *_: pytest.fail("the menu prompted without a terminal"))
        assert runner.menu() == 0
        printed = capsys.readouterr().out
        for entry in runner.CATALOGUE:
            assert entry.does in printed

    def test_a_command_needing_input_says_so_in_the_menu(self, monkeypatch, capsys):
        from benchmarks import runner

        monkeypatch.setattr("sys.stdin.isatty", lambda: False)
        runner.menu()
        printed = capsys.readouterr().out
        for entry in runner.CATALOGUE:
            if entry.needs_input:
                assert f"needs: {entry.needs_input}" in printed

    def test_the_menu_also_asks_for_the_reason_of_a_baseline(self, monkeypatch):
        """The menu has the same rules as the command."""
        from benchmarks import runner

        answers = iter(["1", ""])
        monkeypatch.setattr("builtins.input", lambda *_: next(answers))
        monkeypatch.setattr(
            "benchmarks.runstore.all_runs",
            lambda **_: (type("R", (), {"name": "20260909T100000Z-x", "label": "x"})(),),
        )
        entry = next(e for e in runner.CATALOGUE if e.name == "baseline")
        assert runner._ask_for(entry) is None


class TestComponentCoverage:
    """Which component types the items exercise."""

    def test_the_universe_comes_from_the_schemas_in_this_repo(self):
        from benchmarks import components

        universe = components.universe()
        assert len(universe) > 40, "the component schemas were not found"
        assert "Datepicker" in universe
        assert "FileUpload" in universe
        assert "FileUploadWithTag" not in universe
        assert "LikertItem" not in universe
        assert not any(name.startswith("common-defs") for name in universe)

    def test_it_reports_what_the_items_exercise(self):
        from benchmarks import components

        coverage = components.collect()
        assert coverage.exercised
        assert set(coverage.exercised) <= set(coverage.universe)
        assert set(coverage.never_exercised).isdisjoint(coverage.exercised)

    def test_no_schemas_degrades_rather_than_crashing(self, monkeypatch):
        from benchmarks import components

        monkeypatch.setattr(components, "LAYOUT_SCHEMA_PATH", pathlib_path_that_does_not_exist())
        assert components.universe() == ()
        coverage = components.Coverage(universe=(), exercised=(), unavailable=())
        assert "cannot be computed" in components.render(coverage)[0]

    def test_new_components_are_discovered_from_the_layout_contract(self, monkeypatch, tmp_path):
        from benchmarks import components

        schema_path = tmp_path / "layout.schema.v1.json"
        schema_path.write_text(
            json.dumps({"definitions": {"AnyComponent": {"properties": {"type": {"enum": ["Input", "NewComponent"]}}}}})
        )
        monkeypatch.setattr(components, "LAYOUT_SCHEMA_PATH", schema_path)
        assert components.universe() == ("Input", "NewComponent")


def pathlib_path_that_does_not_exist():
    from pathlib import Path

    return Path("/nonexistent-component-schemas")


class TestTheOutputStaysReadable:
    """A seven-eval run printed hundreds of SDK lines, so a real failure scrolled
    past and the run looked hung."""

    def _record(self, name, message):
        import logging

        return logging.LogRecord(name, logging.ERROR, __file__, 1, message, None, None)

    def test_the_event_loop_noise_is_dropped(self):
        from benchmarks import quiet

        quiet.apply()
        dropped = self._record(
            "asyncio",
            "Task exception was never retrieved\nfuture: <Task finished "
            "coro=<AsyncClient.aclose()> exception=RuntimeError('Event loop is closed')>",
        )
        assert not all(f.filter(dropped) for f in __import__("logging").getLogger("asyncio").filters)

    def test_the_tracer_provider_and_span_context_noise_is_dropped(self):
        import logging

        from benchmarks import quiet

        quiet.apply()
        for name, message in (
            ("opentelemetry.trace", "Overriding of current TracerProvider is not allowed"),
            ("langfuse", "Context error: No active span in current context."),
        ):
            record = self._record(name, message)
            assert not logging.getLogger(name).filter(record), name

    def test_the_attribute_length_warning_is_dropped(self):
        import logging

        from benchmarks import quiet

        quiet.apply()
        dropped = self._record(
            "langfuse",
            "Propagated attribute 'experiment_item_metadata.note' value is over 200 "
            "characters (207 chars). Dropping value.",
        )
        assert not logging.getLogger("langfuse").filter(dropped)

    def test_a_real_error_from_those_loggers_still_prints(self):
        import logging

        from benchmarks import quiet

        quiet.apply()
        for name, message in (
            ("asyncio", "some other asyncio failure"),
            ("langfuse", "authentication failed"),
        ):
            record = self._record(name, message)
            assert logging.getLogger(name).filter(record), name

    def test_applying_twice_does_not_stack_filters(self):
        import logging

        from benchmarks import quiet

        quiet.apply()
        before = len(logging.getLogger("asyncio").filters)
        quiet.apply()
        assert len(logging.getLogger("asyncio").filters) == before


def test_documentation_beside_a_prompt_is_not_a_prompt():
    """An earlier rule `agents/prompts/*` also matched the README and the loader."""
    for path in ("src/AI/assistant/agents/prompts/README.md", "src/AI/assistant/agents/prompts/loader.py"):
        assert impact.analyze([path]).hits == ()


def test_a_prompt_needs_a_new_baseline():
    hits = impact.analyze(["src/AI/assistant/agents/prompts/spec_extraction.md"]).hits

    assert [h.kind for h in hits] == ["prompts"]


def test_a_judge_prompt_in_a_subfolder_needs_a_new_baseline():
    hits = impact.analyze(["src/AI/assistant/agents/prompts/llm-as-a-judge/x.md"]).hits

    assert [h.kind for h in hits] == ["prompts"]


def test_the_check_prints_the_error_of_a_failed_hash(monkeypatch, capsys):
    """Without the error, the job log does not say why the hash failed."""
    from benchmarks import provenance

    def fail():
        raise ImportError("cannot import name '_build_registry'")

    monkeypatch.setitem(provenance.HASHERS, "tools", fail)

    measured = provenance.hashes(on_failure=impact.print_hash_failure)

    error = capsys.readouterr().err
    assert measured["tools"] is None
    assert "The baseline check could not calculate the tools hash:" in error
    assert "ImportError: cannot import name '_build_registry'" in error


def test_the_file_list_can_arrive_on_stdin(monkeypatch, capsys):
    """With xargs, a long list became several runs, and each run got only some of the files."""
    import io

    monkeypatch.setattr("sys.argv", ["impact", "--strict"])
    monkeypatch.setattr(impact, "git_reader", lambda _against: None)
    monkeypatch.setattr("sys.stdin", io.StringIO("src/AI/assistant/benchmarks/decisions.py\n"))

    assert impact._main() == 1
    assert "scoring code" in capsys.readouterr().out


def test_the_check_reads_old_files_at_the_given_base_ref(monkeypatch):
    """If a pull request is for a different branch, the check must not compare it with main."""
    import io

    used = []
    monkeypatch.setattr("sys.argv", ["impact", "--strict", "--against", "feature-a"])
    monkeypatch.setattr(impact, "git_reader", lambda against: used.append(against))
    monkeypatch.setattr("sys.stdin", io.StringIO("src/AI/assistant/README.md\n"))

    impact._main()

    assert used == ["feature-a"]


def test_the_check_reads_old_files_at_origin_main_by_default(monkeypatch):
    import io

    used = []
    monkeypatch.setattr("sys.argv", ["impact"])
    monkeypatch.setattr(impact, "git_reader", lambda against: used.append(against))
    monkeypatch.setattr("sys.stdin", io.StringIO("src/AI/assistant/README.md\n"))

    impact._main()

    assert used == [impact.DEFAULT_BASE_REF]


class TestOnlyACodeChangeCounts:
    """A change to a docstring, a comment or the format needs no run."""

    PATH = "agents/core/tools/edit_file_tool.py"
    SOURCE = '''\
"""Module docstring."""

from pydantic import BaseModel


class Args(BaseModel):
    """Pydantic copies this text into the input schema."""

    path: str


def run(args):
    """Function docstring."""
    return args.path  # a comment
'''

    def _analyze(self, new_source: str | None, old_source: str | None = SOURCE):
        return impact.analyze(
            [self.PATH],
            before=lambda _path: old_source,
            after=lambda _path: new_source,
        )

    def test_a_module_docstring_change_does_not_count(self):
        found = self._analyze(self.SOURCE.replace("Module docstring.", "New text."))
        assert found.hits == ()
        assert found.docs_only == (self.PATH,)
        assert any(self.PATH in line for line in found.explain().details)

    def test_a_function_docstring_change_does_not_count(self):
        assert self._analyze(self.SOURCE.replace("Function docstring.", "New text.")).hits == ()

    def test_a_removed_function_docstring_does_not_count(self):
        assert self._analyze(self.SOURCE.replace('    """Function docstring."""\n', "")).hits == ()

    def test_a_comment_or_format_change_does_not_count(self):
        changed = self.SOURCE.replace("  # a comment", "").replace("return args.path", "return (args.path)")
        assert self._analyze(changed).hits == ()

    def test_a_class_docstring_change_counts(self):
        """Pydantic copies a class docstring into the tool's input schema."""
        found = self._analyze(self.SOURCE.replace("Pydantic copies this text into the input schema.", "New text."))
        assert found.kinds == ("code",)

    def test_a_code_change_counts(self):
        found = self._analyze(self.SOURCE.replace("return args.path", "return args"))
        assert found.kinds == ("code",)

    def test_a_new_file_counts(self):
        assert self._analyze(self.SOURCE, old_source=None).kinds == ("code",)

    def test_a_deleted_file_counts(self):
        assert self._analyze(None).kinds == ("code",)

    def test_a_file_that_does_not_parse_counts(self):
        assert self._analyze(self.SOURCE + "def (:\n").kinds == ("code",)

    def test_a_docstring_change_in_assistant_code_needs_no_run(self):
        found = impact.analyze(
            ["agents/core/loop.py"],
            before=lambda _path: '"""Old."""\n',
            after=lambda _path: '"""New."""\n',
        )
        assert not found.needs_check

    def test_the_check_never_compares_a_markdown_file_as_code(self):
        found = impact.analyze(
            ["agents/prompts/spec_extraction.md"],
            before=lambda _path: "same",
            after=lambda _path: "same",
        )
        assert found.kinds == ("prompts",)

    def test_the_git_reader_reads_the_file_at_the_merge_base(self):
        read = impact.git_reader("HEAD")
        assert read is not None
        assert read("benchmarks/impact.py") is not None
        assert read("benchmarks/no_such_file.py") is None

    def test_an_unknown_base_ref_gives_no_reader(self):
        assert impact.git_reader("no-such-ref-for-this-test") is None
