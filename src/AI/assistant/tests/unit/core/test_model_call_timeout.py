"""A model call that stalls must fail within minutes, not hold the session for the SDK default of 10."""

from __future__ import annotations

import pytest

from agents.core import llm_adapter
from agents.core.llm_adapter import MODEL_CALL_TIMEOUT_SECONDS, AnthropicAdapter, OpenAIAdapter


class _Config:
    OPENAI_BASE_URL: str | None = None
    AZURE_API_KEY: str | None = None
    OPENAI_API_KEY: str | None = None
    AZURE_OPENAI_ENDPOINT = "https://resource.openai.azure.com/"
    AZURE_API_VERSION = "2025-04-01-preview"
    AZURE_ANTHROPIC_ENDPOINT = "https://resource.services.ai.azure.com/anthropic/"
    AZURE_ANTHROPIC_API_KEY = "anthropic-key"
    LLM_REASONING_EFFORT = "low"


@pytest.fixture
def config(monkeypatch):
    fake = _Config()
    monkeypatch.setattr(llm_adapter, "get_config", lambda: fake)
    return fake


class TestEveryClientOfTheLoopHasTheTimeout:
    @pytest.mark.parametrize(
        "settings",
        [
            pytest.param({"AZURE_API_KEY": "azure-key"}, id="azure"),
            pytest.param(
                {"OPENAI_BASE_URL": "https://resource.services.ai.azure.com/openai/v1/", "AZURE_API_KEY": "azure-key"},
                id="base-url",
            ),
            pytest.param({"OPENAI_API_KEY": "openai-key"}, id="openai"),
        ],
    )
    def test_the_openai_client(self, config, settings):
        for name, value in settings.items():
            setattr(config, name, value)

        assert OpenAIAdapter(model="gpt-6.1-terra")._client.timeout == MODEL_CALL_TIMEOUT_SECONDS

    def test_the_anthropic_client(self, config):
        assert AnthropicAdapter(model="claude-sonnet-5")._client.timeout == MODEL_CALL_TIMEOUT_SECONDS
