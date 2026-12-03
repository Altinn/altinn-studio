"""An end to end run must not silently attribute scores to the wrong model."""

from __future__ import annotations

import argparse
import threading
from types import SimpleNamespace

import pytest

from benchmarks import check, registry
from benchmarks.bench_app import BenchApp


def _run_eval_stub(calls: list[str], before=lambda entry: None):
    def run_eval(entry):
        before(entry)
        calls.append(entry.name)
        return SimpleNamespace(item_results=[]), {}, None

    return run_eval


class TestAnE2eRunRequiresAgentModels:
    def test_refuses_when_the_agent_reports_no_models(self, monkeypatch):
        monkeypatch.setattr(check, "agent_role_models", lambda _base: {})
        calls: list[str] = []

        with pytest.raises(SystemExit):
            check.run(
                label="test",
                include_slow=True,
                only=("Benchmarks/app-v9",),
                run_eval=_run_eval_stub(calls),
            )

        assert calls == [], "the app should never be built once attribution is impossible"

    def test_runs_and_records_the_agent_models_when_reported(self, monkeypatch):
        monkeypatch.setattr(check, "agent_role_models", lambda _base: {"actor": "gpt-9-agent"})
        calls: list[str] = []

        run = check.run(
            label="test",
            include_slow=True,
            only=("Benchmarks/app-v9",),
            run_eval=_run_eval_stub(calls),
        )

        assert calls == ["Benchmarks/app-v9"]
        assert run.provenance.models["actor"] == "gpt-9-agent"

    def test_a_non_e2e_run_never_asks_the_agent(self, monkeypatch):
        def fail(_base):
            raise AssertionError("a non-e2e run has no reason to call the agent")

        monkeypatch.setattr(check, "agent_role_models", fail)
        calls: list[str] = []

        check.run(label="test", only=("Gates/scope",), run_eval=_run_eval_stub(calls))

        assert calls == ["Gates/scope"]


class TestTaskForAlsoRefusesWithoutAgentModels:
    """A second, independent call to the agent must not reopen the hole `run` closes."""

    def test_a_given_snapshot_is_used_rather_than_asked_for_again(self, monkeypatch):
        def fail(_base):
            raise AssertionError("the snapshot the run resolved should be reused")

        monkeypatch.setattr(check, "agent_role_models", fail)
        monkeypatch.setattr(check, "new_bench_app", lambda template: BenchApp("ttd", "bench", template))
        args = argparse.Namespace(run_name=None, assets_dir=None)

        task, _, _, model = check.task_for(args, registry.by_name("Benchmarks/app-v9"), {"actor": "gpt-9-snapshot"})

        assert task.role_models["actor"] == "gpt-9-snapshot"
        assert model == "gpt-9-snapshot"
        assert task.app.template == "v9"

    def test_the_run_and_the_task_are_handed_the_same_snapshot(self, monkeypatch):
        reported = ["gpt-9-first", "gpt-9-rebuilt"]
        monkeypatch.setattr(check, "agent_role_models", lambda _base: {"actor": reported.pop(0)})
        planned = (registry.by_name("Benchmarks/app-v9"),)

        snapshot = check.agent_models_for(planned)
        run = check.run(
            label="test",
            include_slow=True,
            only=("Benchmarks/app-v9",),
            agent_models=snapshot,
            run_eval=_run_eval_stub([]),
        )

        assert snapshot["actor"] == "gpt-9-first"
        assert run.provenance.models["actor"] == "gpt-9-first"
        assert reported == ["gpt-9-rebuilt"], "one lookup for the whole run"

    def test_task_for_refuses_when_the_agent_reports_no_models(self, monkeypatch):
        monkeypatch.setattr(check, "agent_role_models", lambda _base: {})
        args = argparse.Namespace(run_name=None, assets_dir=None)

        with pytest.raises(SystemExit):
            check.task_for(args, registry.by_name("Benchmarks/app-v9"))


class TestTheE2eEvalsRunSideBySide:
    V8, V9 = "Benchmarks/app-v8", "Benchmarks/app-v9"
    # Long enough that only a build that never comes times out.
    WAIT_SECONDS = 5

    @pytest.fixture(autouse=True)
    def agent_models(self, monkeypatch):
        monkeypatch.setattr(check, "agent_role_models", lambda _base: {"actor": "gpt-9-agent"})

    def test_both_builds_run_at_the_same_time_on_daemon_threads(self):
        # In series, the first build waits here for one that never starts.
        both_started = threading.Barrier(2, timeout=self.WAIT_SECONDS)
        daemons: list[bool] = []
        calls: list[str] = []

        def wait_for_the_other_build(entry):
            if entry.kind == check.E2E_KIND:
                daemons.append(threading.current_thread().daemon)
                both_started.wait()

        check.run(
            label="test",
            include_slow=True,
            only=("Gates/scope", self.V8, self.V9),
            run_eval=_run_eval_stub(calls, before=wait_for_the_other_build),
        )

        assert calls[0] == "Gates/scope", "the other evals run before the builds start"
        assert sorted(calls[1:]) == [self.V8, self.V9]
        assert daemons == [True, True], "Ctrl-C would wait for a build on a thread that is not a daemon"

    def test_a_failed_build_ends_the_run_without_waiting_for_the_other(self):
        released = threading.Event()
        calls: list[str] = []

        def fail_v9_and_hold_v8(entry):
            if entry.name == self.V9:
                raise SystemExit("Missing required environment variable: AGENT_DESIGNER_API_KEY")
            released.wait(timeout=self.WAIT_SECONDS)

        try:
            with pytest.raises(SystemExit, match="AGENT_DESIGNER_API_KEY"):
                check.run(
                    label="test",
                    include_slow=True,
                    only=(self.V8, self.V9),
                    run_eval=_run_eval_stub(calls, before=fail_v9_and_hold_v8),
                )
            assert calls == [], "the v8 build should still be running"
        finally:
            released.set()
