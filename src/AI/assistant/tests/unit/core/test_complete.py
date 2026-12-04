"""One request without tools, as spec extraction sends it."""

from __future__ import annotations

from pathlib import Path
from types import SimpleNamespace
from unittest.mock import AsyncMock, MagicMock, patch

from agents.core.llm_adapter import AnthropicAdapter, Generation, OpenAIAdapter

from ..attachment_helpers import make_attachment

SPEC = Generation(name="llm_call_planner", role="planner", prompt="the managed prompt")


def _completion(text: str):
    return SimpleNamespace(
        choices=[SimpleNamespace(message=SimpleNamespace(content=text, tool_calls=None), finish_reason="stop")],
        usage=None,
    )


def _with_reply(adapter: OpenAIAdapter, text: str) -> AsyncMock:
    adapter._client = MagicMock()
    adapter._client.chat.completions.create = AsyncMock(return_value=_completion(text))
    return adapter._client.chat.completions.create


def _anthropic_reply(adapter: AnthropicAdapter, text: str) -> AsyncMock:
    reply = SimpleNamespace(content=[SimpleNamespace(type="text", text=text)], stop_reason="end_turn", usage=None)
    adapter._stream_or_fallback = AsyncMock(return_value=reply)
    return adapter._stream_or_fallback


class TestOpenAI:
    async def test_the_reply_is_the_text(self, gpt):
        _with_reply(gpt, '{"title": "Skjema"}')

        assert await gpt.complete("system", "Extract fields", generation=SPEC) == '{"title": "Skjema"}'

    async def test_a_pdf_goes_as_a_file_part_and_no_tools_are_offered(self, gpt, tmp_path: Path):
        create = _with_reply(gpt, "{}")
        pdf = make_attachment(tmp_path, "form.pdf", "application/pdf", b"%PDF")

        await gpt.complete("system", "Extract fields", attachments=[pdf], generation=SPEC)

        sent = create.call_args.kwargs
        assert "tools" not in sent
        assert [part["type"] for part in sent["messages"][1]["content"]] == ["text", "text", "file", "text"]

    async def test_an_empty_system_prompt_is_left_out(self, gpt):
        create = _with_reply(gpt, "{}")

        await gpt.complete("", "Return compact JSON", generation=SPEC)

        assert [message["role"] for message in create.call_args.kwargs["messages"]] == ["user"]


class TestAnthropic:
    async def test_an_empty_system_prompt_is_left_out(self, claude):
        """The compact retry sends none, and Anthropic rejects an empty text block."""
        sent = _anthropic_reply(claude, "{}")

        await claude.complete("", "Return compact JSON", generation=SPEC)

        assert "system" not in sent.call_args.kwargs["kwargs"]

    async def test_the_reply_is_the_text(self, claude):
        _anthropic_reply(claude, '{"title": "Skjema"}')

        assert await claude.complete("system", "Extract fields", generation=SPEC) == '{"title": "Skjema"}'


async def test_the_trace_carries_the_callers_name_role_and_prompt(gpt, tmp_path: Path):
    _with_reply(gpt, "{}")
    pdf = make_attachment(tmp_path, "form.pdf", "application/pdf", b"%PDF")

    with patch("agents.core.llm_adapter.trace_generation") as traced:
        await gpt.complete("system", "Extract fields", attachments=[pdf], generation=SPEC)

    (name,), kwargs = traced.call_args
    assert name == "llm_call_planner"
    assert kwargs["metadata"]["role"] == "planner"
    assert kwargs["prompt"] == "the managed prompt"
    assert kwargs["input"]["attachments"] == ["form.pdf"]
