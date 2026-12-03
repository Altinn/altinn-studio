from types import SimpleNamespace

import pytest

from agents.core import llm_adapter
from agents.core.llm_adapter import MODEL_CALL_TIMEOUT_SECONDS, AnthropicAdapter, OpenAIAdapter

AZURE = SimpleNamespace(
    OPENAI_BASE_URL=None,
    AZURE_API_KEY="azure-key",
    AZURE_OPENAI_ENDPOINT="https://resource.openai.azure.com/",
    AZURE_API_VERSION="2025-04-01-preview",
    LLM_REASONING_EFFORT="low",
    AZURE_ANTHROPIC_ENDPOINT="https://resource.services.ai.azure.com/anthropic/",
    AZURE_ANTHROPIC_API_KEY="anthropic-key",
)


@pytest.mark.parametrize("adapter", [OpenAIAdapter, AnthropicAdapter])
def test_the_loop_client_is_built_with_the_timeout(monkeypatch, adapter):
    monkeypatch.setattr(llm_adapter, "get_config", lambda: AZURE)

    assert adapter(model="model")._client.timeout == MODEL_CALL_TIMEOUT_SECONDS
