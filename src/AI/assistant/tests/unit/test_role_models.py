"""Which model each role resolves to."""

from __future__ import annotations

import pytest

from agents.core import llm_adapter
from shared.config import base_config
from shared.config.base_config import resolved_role_models


class _Config:
    LLM_MODEL_ACTOR = "actor-model"
    LLM_MODEL_PLANNER = "planner-model"
    DECISION_MODEL = "decision-model"
    AZURE_API_KEY = "a-key"
    AZURE_OPENAI_ENDPOINT = "https://resource.openai.azure.com/"
    AZURE_API_VERSION = "2025-04-01-preview"
    OPENAI_BASE_URL = None
    LLM_REASONING_EFFORT = "low"


@pytest.fixture
def config(monkeypatch):
    fake = _Config()
    monkeypatch.setattr(base_config, "get_config", lambda: fake)
    monkeypatch.setattr(llm_adapter, "get_config", lambda: fake)
    return fake


class TestTheNamedRoles:
    def test_each_role_reports_its_own_key(self, config):
        models = resolved_role_models()

        assert models["actor"] == "actor-model"
        assert models["planner"] == "planner-model"

    def test_the_decision_model_is_reported_beside_the_llm_roles(self, config):
        """It judges every request, so a benchmark run has to say which one did."""
        assert resolved_role_models()["decision"] == "decision-model"

    @pytest.mark.parametrize("role", ["actor", "planner"])
    def test_the_adapter_runs_the_model_the_role_reports(self, config, role):
        assert llm_adapter.build_adapter(role).model == resolved_role_models()[role]

    def test_an_unknown_role_is_refused_rather_than_run_on_some_model(self, config):
        with pytest.raises(ValueError, match="Unknown model role 'default'"):
            llm_adapter.build_adapter("default")
