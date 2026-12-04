"""Each model call sees placeholders in place of personal identifiers, and its caller gets the real values back."""

from __future__ import annotations

import json
import uuid
from pathlib import Path
from types import SimpleNamespace
from typing import Any, cast
from unittest.mock import AsyncMock, MagicMock, patch

import httpx

from agents.core.llm_adapter import AnthropicAdapter, Generation
from agents.core.messages import AssistantMessage, Message, TextBlock, ToolResultBlock, ToolUseBlock, UserMessage
from agents.graph import runner
from agents.graph.state import AgentState
from agents.services.decisions.gates import judge_request
from shared.utils.pii_masking import current_masker, session_masker

from .attachment_helpers import make_attachment

# The repository is public, so the values are made up. test_pii_detection.py says where each comes from.
EMAIL = "kari.nordmann@example.com"
PHONE = "68051234"
NATIONAL_ID = "14035550047"

CONVERSATION: list[Message] = [
    UserMessage(content=f"Legg til {EMAIL} som kontaktadresse"),
    AssistantMessage(content=[ToolUseBlock(id="t1", name="read_file", input={"path": "kontakt.md"})]),
    UserMessage(content=[ToolResultBlock(tool_use_id="t1", content=f"Telefon: {PHONE}")]),
]
SYSTEM_PROMPT = f"- Goal: Legg til {EMAIL} som kontaktadresse"
REPLY = "Skriver MASKED_EMAIL_1 og MASKED_PHONE_1."
WRITE_INPUT = {"path": "kontakt.md", "content": "MASKED_EMAIL_1, MASKED_PHONE_1", "lines": ["MASKED_EMAIL_1"]}


def _sent_text(payload: Any) -> str:
    return json.dumps(payload, ensure_ascii=False)


class TestAnthropicAdapter:
    async def _chat(self, claude: AnthropicAdapter, on_text_delta=None) -> tuple[AssistantMessage, dict]:
        sent: dict = {}

        async def stream(*, kwargs, on_text_delta, on_tool_use_start):
            sent.update(kwargs)
            if on_text_delta:
                for accumulated in ("Skriver MAS", "Skriver MASKED_EMAIL_1 og ", REPLY):
                    on_text_delta("", accumulated)
            return SimpleNamespace(
                content=[
                    SimpleNamespace(type="text", text=REPLY),
                    SimpleNamespace(type="tool_use", id="t2", name="write_file", input=WRITE_INPUT),
                ],
                stop_reason="tool_use",
                usage=None,
            )

        claude._stream_or_fallback = stream
        response = await claude.chat(CONVERSATION, SYSTEM_PROMPT, [], on_text_delta=on_text_delta)
        return response, sent

    async def test_the_model_sees_placeholders(self, claude):
        _, sent = await self._chat(claude)

        assert sent["system"][0]["text"] == "- Goal: Legg til MASKED_EMAIL_1 som kontaktadresse"
        assert sent["messages"][0]["content"] == "Legg til MASKED_EMAIL_1 som kontaktadresse"
        assert sent["messages"][2]["content"][0]["content"] == "Telefon: MASKED_PHONE_1"
        assert EMAIL not in _sent_text(sent) and PHONE not in _sent_text(sent)

    async def test_the_answer_and_the_tool_call_have_the_values(self, claude):
        response, _ = await self._chat(claude)

        assert response.content[0] == TextBlock(text=f"Skriver {EMAIL} og {PHONE}.")
        assert response.content[1] == ToolUseBlock(
            id="t2",
            name="write_file",
            input={"path": "kontakt.md", "content": f"{EMAIL}, {PHONE}", "lines": [EMAIL]},
        )

    async def test_the_streamed_text_has_the_values(self, claude):
        streamed: list[tuple[str, str]] = []

        await self._chat(claude, on_text_delta=lambda delta, accumulated: streamed.append((delta, accumulated)))

        assert streamed == [
            ("Skriver ", "Skriver "),
            (f"{EMAIL} og ", f"Skriver {EMAIL} og "),
            (f"{PHONE}.", f"Skriver {EMAIL} og {PHONE}."),
        ]


class TestOpenAIAdapter:
    async def test_the_model_sees_placeholders_and_the_caller_gets_the_values(self, gpt):
        call = SimpleNamespace(id="t2", function=SimpleNamespace(name="write_file", arguments=json.dumps(WRITE_INPUT)))
        completion = SimpleNamespace(
            choices=[
                SimpleNamespace(message=SimpleNamespace(content=REPLY, tool_calls=[call]), finish_reason="tool_calls")
            ],
            usage=None,
        )
        gpt._client = MagicMock()
        gpt._client.chat.completions.create = AsyncMock(return_value=completion)

        response = await gpt.chat(CONVERSATION, SYSTEM_PROMPT, [])

        sent = gpt._client.chat.completions.create.call_args.kwargs["messages"]
        assert "MASKED_EMAIL_1" in sent[0]["content"]
        assert EMAIL not in _sent_text(sent) and PHONE not in _sent_text(sent)
        assert response.content[0] == TextBlock(text=f"Skriver {EMAIL} og {PHONE}.")
        assert isinstance(response.content[1], ToolUseBlock)
        assert response.content[1].input["content"] == f"{EMAIL}, {PHONE}"


class TestComplete:
    async def test_text_is_masked_and_a_pdf_goes_as_it_is(self, claude, tmp_path: Path):
        pdf = make_attachment(tmp_path, f"{NATIONAL_ID}.pdf", "application/pdf", f"%PDF fnr {NATIONAL_ID}".encode())
        notes = make_attachment(tmp_path, "notater.md", "text/markdown", f"Telefon: {PHONE}".encode())
        sent: dict = {}

        async def stream(*, kwargs, on_text_delta, on_tool_use_start):
            sent.update(kwargs)
            return SimpleNamespace(
                content=[SimpleNamespace(type="text", text='{"title": "Kontakt MASKED_EMAIL_1"}')],
                stop_reason="end_turn",
                usage=None,
            )

        claude._stream_or_fallback = stream

        response = await claude.complete(
            "Hent ut feltene",
            f"Skjema for {EMAIL}",
            attachments=[pdf, notes],
            generation=Generation(name="spec", role="planner"),
        )

        blocks = sent["messages"][0]["content"]
        document = next(block for block in blocks if block["type"] == "document")
        assert document["source"]["data"] == pdf.data_base64
        assert document["title"] == "MASKED_NATIONAL_ID_1.pdf"
        assert blocks[0]["text"] == "Skjema for MASKED_EMAIL_1"
        assert "Telefon: MASKED_PHONE_1" in _sent_text(blocks)
        assert EMAIL not in _sent_text(blocks) and PHONE not in _sent_text(blocks)
        assert response == f'{{"title": "Kontakt {EMAIL}"}}'


class TestDecisionsGate:
    async def test_the_request_and_the_turns_before_it_are_masked(self):
        sent: list[dict] = []

        def handler(request: httpx.Request) -> httpx.Response:
            sent.append(json.loads(request.content))
            return httpx.Response(200, json={"answers": []})

        real_client = httpx.AsyncClient
        with patch(
            "agents.services.decisions.client.httpx.AsyncClient",
            lambda **kwargs: real_client(transport=httpx.MockTransport(handler), **kwargs),
        ):
            await judge_request(f"Bruk {EMAIL}", conversation=[{"role": "assistant", "content": f"Ring {PHONE}?"}])

        request = sent[0]["input"][-1]["content"]
        assert "Bruk MASKED_EMAIL_1" in request and "Ring MASKED_PHONE_1?" in request
        assert EMAIL not in request and PHONE not in request


async def test_every_model_call_of_a_run_uses_the_masker_of_the_session():
    used = []

    async def run_once(state, event_sink):
        used.append(current_masker())

    session_id = uuid.uuid4().hex
    with patch.object(runner, "run_once", run_once):
        await runner.run_in_background(cast(AgentState, SimpleNamespace(session_id=session_id)), MagicMock())

    with session_masker(session_id) as masker:
        assert used == [masker]
