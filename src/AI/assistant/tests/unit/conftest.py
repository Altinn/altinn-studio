"""Model adapters that make no client, for tests that replace the provider's response."""

from __future__ import annotations

from unittest.mock import patch

import pytest

from agents.core.llm_adapter import AnthropicAdapter, OpenAIAdapter


@pytest.fixture
def gpt() -> OpenAIAdapter:
    with patch.object(OpenAIAdapter, "__init__", lambda self, **kw: None):
        made = OpenAIAdapter(model="gpt-5.6-terra")
    made.model = "gpt-5.6-terra"
    made.max_tokens = 1024
    made._is_reasoning = True
    made._reasoning_effort = "low"
    return made


@pytest.fixture
def claude() -> AnthropicAdapter:
    with patch.object(AnthropicAdapter, "__init__", lambda self, **kw: None):
        made = AnthropicAdapter(model="claude-sonnet-5-5")
    made.model = "claude-sonnet-5-5"
    made.max_tokens = 1024
    return made
