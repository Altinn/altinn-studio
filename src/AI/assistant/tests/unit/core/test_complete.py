"""One request without tools, as spec extraction sends it."""

from __future__ import annotations

from pathlib import Path
from unittest.mock import patch

from agents.core.llm_adapter import Generation

from ..attachment_helpers import make_attachment
from ..model_replies import answer_anthropic, answer_openai, anthropic_message, openai_completion

SPEC = Generation(name="llm_call_planner", role="planner", prompt="the managed prompt")


class TestOpenAI:
    async def test_the_reply_is_the_text(self, gpt):
        answer_openai(gpt, openai_completion('{"title": "Skjema"}'))

        assert await gpt.complete("system", "Extract fields", generation=SPEC) == '{"title": "Skjema"}'

    async def test_a_pdf_goes_as_a_file_part_and_no_tools_are_offered(self, gpt, tmp_path: Path):
        create = answer_openai(gpt, openai_completion("{}"))
        pdf = make_attachment(tmp_path, "form.pdf", "application/pdf", b"%PDF")

        await gpt.complete("system", "Extract fields", attachments=[pdf], generation=SPEC)

        sent = create.call_args.kwargs
        assert "tools" not in sent
        assert [part["type"] for part in sent["messages"][1]["content"]] == ["text", "text", "file", "text"]


class TestAnthropic:
    async def test_the_reply_is_the_text(self, claude):
        answer_anthropic(claude, anthropic_message('{"title": "Skjema"}'))

        assert await claude.complete("system", "Extract fields", generation=SPEC) == '{"title": "Skjema"}'


async def test_the_trace_carries_the_callers_name_role_and_prompt(gpt, tmp_path: Path):
    answer_openai(gpt, openai_completion("{}"))
    pdf = make_attachment(tmp_path, "form.pdf", "application/pdf", b"%PDF")

    with patch("agents.core.llm_adapter.trace_generation") as traced:
        await gpt.complete("system", "Extract fields", attachments=[pdf], generation=SPEC)

    (name,), kwargs = traced.call_args
    assert name == "llm_call_planner"
    assert kwargs["metadata"]["role"] == "planner"
    assert kwargs["prompt"] == "the managed prompt"
    assert kwargs["input"]["attachments"] == ["form.pdf"]
