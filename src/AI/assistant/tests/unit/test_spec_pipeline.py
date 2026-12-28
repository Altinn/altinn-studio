"""Spec extraction keeps the event loop free while it loads its prompts."""

from __future__ import annotations

import threading
from pathlib import Path
from unittest.mock import AsyncMock, MagicMock, patch

from agents.workflows.spec import pipeline

from .attachment_helpers import make_attachment


async def test_the_prompts_load_beside_the_event_loop(tmp_path: Path):
    threads: list[threading.Thread] = []

    def loader(result):
        def load(*_args, **_kwargs):
            threads.append(threading.current_thread())
            return result

        return load

    adapter = MagicMock(model="planner-model", complete=AsyncMock(return_value="{}"))
    pdf = make_attachment(tmp_path, "form.pdf", "application/pdf", b"%PDF")
    with (
        patch.object(pipeline, "get_prompt_with_langfuse", loader(("system", None))),
        patch.object(pipeline, "render_template", loader("user")),
        patch.object(pipeline, "build_adapter", return_value=adapter),
    ):
        await pipeline.run_spec_pipeline("Bygg skjemaet", [pdf])

    assert len(threads) == 2
    assert threading.current_thread() not in threads
