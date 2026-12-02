"""The experiment task, with the live stack faked out."""

from __future__ import annotations

import base64
from pathlib import Path

import pytest

from agents.services.git.git_ops import FileChange
from benchmarks import agent_task
from benchmarks.agent_task import STRUCTURAL_SCORE_NAMES, AgentTask, app_files, apply_changes, item_field
from benchmarks.bench_app import BenchApp
from benchmarks.evaluators import Score
from benchmarks.experiment import SCORES_KEY
from benchmarks.rubric import RUBRIC_VERSION

RUBRIC = {"rubric_version": RUBRIC_VERSION, "expected_pages": 2}
CHANGE = FileChange(path="App/a.txt", baseSha256=None, dataBase64=base64.b64encode(b"new").decode())


def _item(**overrides):
    item = {
        "id": "item-1",
        "input": {"goal": "lag et skjema"},
        "expected_output": RUBRIC,
        "metadata": {},
        "dataset_id": "ds-1",
    }
    item.update(overrides)
    return item


def _clone(repo, branch, destination: Path, api_key) -> Path:
    (destination / "App").mkdir(parents=True)
    (destination / "App" / "old.txt").write_text("old", encoding="utf-8")
    return destination


@pytest.fixture
def task(monkeypatch, tmp_path):
    """A task whose agent always succeeds with one saved file."""
    monkeypatch.setenv("AGENT_DESIGNER_API_KEY", "key")
    monkeypatch.setattr(agent_task, "start_agent", lambda *a, **k: None)
    monkeypatch.setattr(
        agent_task,
        "await_workflow",
        lambda *a, **k: {"status": "done", "success": True, "last_message": {"changes": [CHANGE]}},
    )
    monkeypatch.setattr(agent_task, "clone_branch", _clone)
    monkeypatch.setattr(agent_task, "load_app", lambda path, template=None: object())
    monkeypatch.setattr(
        agent_task.app_checks, "evaluate", lambda app, rubric: [Score("bench_pages", 1.0, "BOOLEAN", "2/2")]
    )
    monkeypatch.setattr(
        agent_task.build_check, "run", lambda app_dir: [Score("bench_app_builds", 1.0, "BOOLEAN", "built")]
    )
    return AgentTask(
        agent_base="http://agent",
        assets_dir=tmp_path,
        run_name="run-a",
        app=BenchApp("ttd", "bench", "v9"),
    )


class TestTheOutputCarriesTheScores:
    def test_scores_are_returned_under_the_key_the_evaluators_read(self, task):
        output = task(item=_item())

        names = [score.name for score in output[SCORES_KEY]]
        assert "bench_completed" in names
        assert "bench_pages" in names
        assert "bench_app_builds" in names

    def test_the_session_is_reported_so_a_run_can_be_traced_back(self, task):
        output = task(item=_item())

        assert output["session_id"]

    def test_a_finished_workflow_scores_completed(self, task):
        output = task(item=_item())

        completed = next(s for s in output[SCORES_KEY] if s.name == "bench_completed")
        assert completed.value == 1.0


class TestAnUnusableItemFails:
    """`run_experiment` isolates and records a failing item."""

    def test_a_missing_goal_raises(self, task):
        with pytest.raises(ValueError, match=r"no input\.goal"):
            task(item=_item(input={}))

    def test_a_stale_rubric_raises(self, task):
        with pytest.raises(ValueError, match="not a v"):
            task(item=_item(expected_output={"rubric_version": "0", "expected_pages": 1}))

    def test_the_rubric_error_says_how_to_fix_it(self, task):
        with pytest.raises(ValueError, match="rubric --from-app"):
            task(item=_item(expected_output={}))


class TestAnAppThatWasNeverBuilt:
    """A build that stops to ask is one failure, so the app scores are left out rather than set to zero."""

    def test_it_scores_built_zero_with_what_the_assistant_said(self, task, monkeypatch):
        monkeypatch.setattr(
            agent_task,
            "await_workflow",
            lambda *a, **k: {"status": "done", "success": True, "last_message": {"content": "Hva skal E2 være?"}},
        )

        output = task(item=_item())

        scored = {s.name: s for s in output[SCORES_KEY]}
        assert scored["bench_built"].value == 0.0
        assert "Hva skal E2 være?" in scored["bench_built"].comment
        assert not set(scored) & set(STRUCTURAL_SCORE_NAMES)

    def test_a_built_app_scores_built_one(self, task):
        output = task(item=_item())

        assert next(s for s in output[SCORES_KEY] if s.name == "bench_built").value == 1.0


class TestTheAppGoesInAndTheChangeSetComesOut:
    """The bench sends the files and applies the answer, as Designer does."""

    def test_the_agent_gets_the_files_of_the_app_and_scores_them_with_the_changes(self, task, monkeypatch):
        sent, scored = [], []
        monkeypatch.setattr(agent_task, "start_agent", lambda *args, **kwargs: sent.append(args[5]))
        monkeypatch.setattr(
            agent_task, "load_app", lambda path, template=None: scored.append((path / "App/a.txt").read_bytes())
        )

        task(item=_item())

        assert [file["path"] for file in sent[0]] == ["App/old.txt"]
        assert scored == [b"new"]

    def test_the_files_leave_out_git(self, tmp_path):
        (tmp_path / ".git").mkdir()
        (tmp_path / ".git" / "HEAD").write_text("ref", encoding="utf-8")
        (tmp_path / "App.sln").write_bytes(b"\xef\xbb\xbfsln\r\n")

        assert app_files(tmp_path) == [
            {"path": "App.sln", "dataBase64": base64.b64encode(b"\xef\xbb\xbfsln\r\n").decode()}
        ]

    def test_a_change_writes_and_a_deletion_removes(self, tmp_path):
        (tmp_path / "gone.txt").write_text("old", encoding="utf-8")

        apply_changes(tmp_path, [CHANGE, FileChange(path="gone.txt", baseSha256="x", dataBase64=None)])

        assert (tmp_path / "App/a.txt").read_bytes() == b"new"
        assert not (tmp_path / "gone.txt").exists()


class TestTheAgentTraceJoinsTheRun:
    """The SDK traces the task, but the agent is a separate service with its own
    trace. It is handed the experiment context so both land in the dataset run."""

    def test_the_context_names_the_run_and_the_item(self, task):
        context = task.experiment_context(_item())

        assert context["experimentName"] == "run-a"
        assert context["datasetId"] == "ds-1"
        assert context["itemId"] == "item-1"

    def test_the_experiment_id_is_stable_within_a_run(self, task):
        assert task.experiment_context(_item()) == task.experiment_context(_item())

    def test_a_different_run_gets_a_different_id(self, task):
        other = AgentTask(agent_base="http://agent", assets_dir=Path("."), run_name="run-b", app=task.app)

        assert task.experiment_context(_item())["experimentId"] != other.experiment_context(_item())["experimentId"]


class TestItemFieldHandlesBothShapes:
    """Items arrive as SDK objects from a dataset and as dicts from a local list,
    and the two spell expected output differently."""

    def test_a_dict_item_with_the_wire_spelling(self):
        assert item_field({"expectedOutput": RUBRIC}, "expected_output") == RUBRIC

    def test_a_dict_item_with_the_python_spelling(self):
        assert item_field({"expected_output": RUBRIC}, "expected_output") == RUBRIC

    def test_an_object_item(self):
        class Item:
            expected_output = RUBRIC

        assert item_field(Item(), "expected_output") == RUBRIC

    def test_a_missing_field_is_none(self):
        assert item_field({}, "metadata") is None
