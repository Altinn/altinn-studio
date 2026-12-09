"""Attachments, and the content each provider receives for them, for tests of how attachments reach the model."""

from __future__ import annotations

from base64 import b64encode
from pathlib import Path

from agents.core.llm_adapter import _message_to_anthropic, _message_to_openai, attachment_blocks
from agents.core.messages import ContentBlock, TextBlock, UserMessage
from shared.models.attachments import AgentAttachment


def make_attachment(tmp_path: Path, name: str, mime: str, payload: bytes) -> AgentAttachment:
    file_path = tmp_path / name
    file_path.write_bytes(payload)
    return AgentAttachment(
        name=name,
        mime_type=mime,
        size=len(payload),
        path=file_path,
        data_base64=b64encode(payload).decode("ascii"),
    )


def attachment_block(attachment: AgentAttachment) -> ContentBlock:
    """What one attachment becomes, between the delimiters."""
    return attachment_blocks([attachment])[1]


def _message(prompt: str, attachments: list[AgentAttachment]) -> UserMessage:
    return UserMessage(content=[TextBlock(text=prompt), *attachment_blocks(attachments)])


def anthropic_content(prompt: str, attachments: list[AgentAttachment]) -> list[dict]:
    """The content blocks of the user message the Anthropic adapter sends."""
    content = _message_to_anthropic(_message(prompt, attachments))["content"]
    assert isinstance(content, list)
    return content


def openai_content(prompt: str, attachments: list[AgentAttachment]) -> list[dict]:
    """The content parts of the user message the OpenAI adapter sends. Fail when the content is plain text."""
    [message] = _message_to_openai(_message(prompt, attachments))
    assert isinstance(message["content"], list)
    return message["content"]


def openai_text(prompt: str, attachments: list[AgentAttachment]) -> str:
    """The user message the OpenAI adapter sends when every block is text. Fail when the content has parts."""
    [message] = _message_to_openai(_message(prompt, attachments))
    assert isinstance(message["content"], str)
    return message["content"]
