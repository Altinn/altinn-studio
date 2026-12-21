"""Replies in each provider SDK's shape, for tests that replace the response of the `gpt` and `claude` adapters."""

from __future__ import annotations

from types import SimpleNamespace
from typing import Any
from unittest.mock import AsyncMock, MagicMock

from agents.core.llm_adapter import AnthropicAdapter, OpenAIAdapter


def openai_completion(
    text: str, *, tool_calls: list[Any] | None = None, finish_reason: str = "stop", usage: Any = None
) -> SimpleNamespace:
    return SimpleNamespace(
        choices=[
            SimpleNamespace(message=SimpleNamespace(content=text, tool_calls=tool_calls), finish_reason=finish_reason)
        ],
        usage=usage,
    )


def anthropic_message(text: str, *, usage: Any = None) -> SimpleNamespace:
    return SimpleNamespace(content=[SimpleNamespace(type="text", text=text)], stop_reason="end_turn", usage=usage)


def answer_openai(adapter: OpenAIAdapter, completion: SimpleNamespace) -> AsyncMock:
    """Answer every request with the completion, and return the mock that records the requests."""
    adapter._client = MagicMock()
    adapter._client.chat.completions.create = AsyncMock(return_value=completion)
    return adapter._client.chat.completions.create


def answer_anthropic(adapter: AnthropicAdapter, message: SimpleNamespace) -> AsyncMock:
    """Answer every request with the message, and return the mock that records the requests."""
    adapter._stream_or_fallback = AsyncMock(return_value=message)
    return adapter._stream_or_fallback
