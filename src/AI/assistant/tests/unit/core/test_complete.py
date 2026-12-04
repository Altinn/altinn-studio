"""One request without tools, as spec extraction sends it."""

from __future__ import annotations

from pathlib import Path
from unittest.mock import patch

from agents.core.llm_adapter import Generation

from ..attachment_helpers import make_attachment
from ..model_replies import answer_openai, openai_completion

SPEC = Generation(name="llm_call_planner", role="planner", prompt="the managed prompt")


async def test_the_prompt_and_a_pdf_go_without_tools_and_the_text_comes_back(gpt, tmp_path: Path):
    create = answer_openai(gpt, openai_completion('{"title": "Skjema"}'))
    pdf = make_attachment(tmp_path, "form.pdf", "application/pdf", b"%PDF")

    reply = await gpt.complete("system", "Extract fields", attachments=[pdf], generation=SPEC)

    sent = create.call_args.kwargs
    assert reply == '{"title": "Skjema"}'
    assert "tools" not in sent
    assert [part["type"] for part in sent["messages"][1]["content"]] == ["text", "text", "file", "text"]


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
