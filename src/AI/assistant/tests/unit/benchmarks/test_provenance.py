"""Tests for the models axis, the system_prompt and tools hashes, and the provenance of a run."""

from __future__ import annotations

from dataclasses import replace
from pathlib import Path

import pytest

from agents.altinn import app_version
from agents.core import skills
from benchmarks import provenance


@pytest.fixture
def example_skill(tmp_path, monkeypatch) -> Path:
    """The only bundled skill, with one reference file."""
    skill_dir = tmp_path / "studio-example"
    (skill_dir / "references").mkdir(parents=True)
    (skill_dir / "SKILL.md").write_text("---\nname: studio-example\ndescription: An example.\n---\nBody.\n")
    (skill_dir / "references" / "v9.md").write_text("v9 text.\n")
    monkeypatch.setattr(skills, "_DEFAULT_SKILLS_DIR", tmp_path)
    monkeypatch.setattr(skills, "ASSISTANT_SKILLS", ("studio-example",))
    return skill_dir


class TestModelsAxisProvenance:
    def test_agent_models_override_the_local_ones(self):
        state = provenance.collect(agent_models={"actor": "gpt-9-agent"})

        assert state.models["actor"] == "gpt-9-agent"

    def test_the_decision_model_is_recorded(self):
        from shared.config import get_config

        assert provenance.collect().models["decision"] == get_config().DECISION_MODEL

    def test_agent_models_are_noted_as_coming_from_the_agent(self):
        state = provenance.collect(agent_models={"actor": "gpt-9-agent"})

        assert any("agent" in note for note in state.notes)

    def test_no_note_when_nothing_came_from_the_agent(self):
        state = provenance.collect(agent_models={})

        assert not any("agent" in note for note in state.notes)

    def test_a_role_the_agent_does_not_run_is_ignored(self):
        state = provenance.collect(agent_models={"not-a-live-role": "x"})

        assert "not-a-live-role" not in state.models
        assert not any("agent" in note for note in state.notes)


class TestHashesCoverEveryAppVersion:
    """A change to the v9 prompt text must change a hash."""

    def test_the_v9_prompt_text_moves_the_system_prompt_hash(self, monkeypatch):
        before = provenance._hash_system_prompt()
        changed = replace(app_version.V9_PROFILE, version_rules_prompt="changed")
        monkeypatch.setattr(app_version, "APP_VERSION_PROFILES", (app_version.V8_PROFILE, changed))

        assert provenance._hash_system_prompt() != before

    def test_the_final_answer_text_moves_the_system_prompt_hash(self, monkeypatch):
        """`build_system_prompt` adds this section after the stable prefix."""
        from agents.core import context

        before = provenance._hash_system_prompt()
        monkeypatch.setattr(context, "_FINAL_ANSWER", "changed")

        assert provenance._hash_system_prompt() != before

    def test_the_read_only_final_answer_text_moves_the_system_prompt_hash(self, monkeypatch):
        from agents.core import context

        before = provenance._hash_system_prompt()
        monkeypatch.setattr(context, "_FINAL_ANSWER_READ_ONLY", "changed")

        assert provenance._hash_system_prompt() != before

    def test_the_date_of_today_does_not_move_the_system_prompt_hash(self, monkeypatch):
        """If the hash changes every day, it cannot compare two runs."""
        from datetime import date

        from agents.core import context

        class LaterDate(date):
            @classmethod
            def today(cls):
                return cls(2099, 12, 31)

        before = provenance._hash_system_prompt()
        monkeypatch.setattr(context, "date", LaterDate)

        assert provenance._hash_system_prompt() == before

    def test_the_tool_list_moves_the_tools_hash(self, monkeypatch):
        """The tool list is in the agentic loop step, which is not a tools file."""
        from agents.graph.nodes import agentic_loop_node

        before = provenance._hash_tools()
        all_tools = agentic_loop_node._internal_tools
        monkeypatch.setattr(agentic_loop_node, "_internal_tools", lambda skills: all_tools(skills)[1:])

        assert provenance._hash_tools() != before


class TestSkills:
    """The hashes include the name and the description of each skill, but not its body or reference files."""

    def test_the_body_and_the_reference_files_of_a_skill_move_no_hash(self, example_skill):
        before = provenance.hashes()
        assert None not in before.values()
        (example_skill / "SKILL.md").write_text("---\nname: studio-example\ndescription: An example.\n---\nChanged.\n")
        (example_skill / "references" / "v9.md").write_text("Changed.\n")

        assert provenance.hashes() == before

    def test_a_description_moves_the_system_prompt_hash(self, example_skill):
        before = provenance._hash_system_prompt()
        (example_skill / "SKILL.md").write_text("---\nname: studio-example\ndescription: Changed.\n---\nBody.\n")

        assert provenance._hash_system_prompt() != before

    def test_a_skill_the_assistant_does_not_list_moves_no_hash(self, example_skill):
        before = provenance.hashes()
        other = example_skill.parent / "studio-other"
        other.mkdir()
        (other / "SKILL.md").write_text("---\nname: studio-other\ndescription: Another.\n---\nBody.\n")

        assert provenance.hashes() == before

    def test_a_new_skill_moves_both_hashes(self, example_skill, monkeypatch):
        before = provenance.hashes()
        other = example_skill.parent / "studio-other"
        other.mkdir()
        (other / "SKILL.md").write_text("---\nname: studio-other\ndescription: Another.\n---\nBody.\n")
        monkeypatch.setattr(skills, "ASSISTANT_SKILLS", ("studio-example", "studio-other"))
        after = provenance.hashes()

        assert after["system_prompt"] != before["system_prompt"]
        assert after["tools"] != before["tools"]


class TestAFailedHash:
    """A run records a failed hash as None. The gate also needs the error."""

    def _fail(self):
        raise ImportError("no module named 'agents.core.skills'")

    def test_a_failed_hash_is_none(self, monkeypatch):
        monkeypatch.setitem(provenance.HASHERS, "tools", self._fail)

        measured = provenance.hashes()

        assert measured["tools"] is None
        assert measured["system_prompt"] is not None

    def test_the_caller_gets_the_error_of_a_failed_hash(self, monkeypatch):
        monkeypatch.setitem(provenance.HASHERS, "tools", self._fail)
        failures = []

        provenance.hashes(on_failure=lambda axis, error: failures.append((axis, str(error))))

        assert failures == [("tools", "no module named 'agents.core.skills'")]
