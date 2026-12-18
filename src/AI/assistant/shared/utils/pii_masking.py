"""Masks personal identifiers before a model call or a trace, so the model provider and Langfuse do not get them.

A value keeps its placeholder, such as MASKED_EMAIL_1, for the whole session. Traces are never unmasked. The
placeholders have no « » around them, because Norwegian text uses those as quotation marks.
"""

from __future__ import annotations

import re
import threading
from collections import Counter
from collections.abc import Callable, Collection, Iterator, Mapping
from contextlib import contextmanager
from contextvars import ContextVar
from typing import Any

from pydantic import BaseModel

from .pii_detection import find_pii

_PLACEHOLDER = re.compile(r"MASKED_[A-Z_]+_[0-9]+(?![0-9])")
# The end of a text that streams can be the start of a placeholder, or a placeholder that more digits can follow.
_PLACEHOLDER_START = re.compile(r"M(?:A(?:S(?:K(?:E(?:D(?:_[A-Z_]*[0-9]*)?)?)?)?)?)?$")


class PiiMasker:
    """The placeholders of one session."""

    def __init__(self) -> None:
        self._placeholders: dict[str, str] = {}
        self._values: dict[str, str] = {}
        self._counts: Counter[str] = Counter()
        self._lock = threading.Lock()

    def mask(self, text: str) -> str:
        """Replace each identifier, and each known value even where the detector misses it, with its placeholder."""
        with self._lock:
            for match in find_pii(text):
                if match.value not in self._placeholders:
                    self._counts[match.category] += 1
                    placeholder = f"MASKED_{match.category}_{self._counts[match.category]}"
                    self._placeholders[match.value] = placeholder
                    self._values[placeholder] = match.value
            # The longest value first, so a value inside a longer value does not split it.
            for value in sorted(self._placeholders, key=len, reverse=True):
                text = re.sub(rf"(?<![0-9]){re.escape(value)}(?![0-9])", self._placeholders[value], text)
            return text

    def unmask(self, text: str) -> str:
        """Replace each known placeholder in `text` with its value."""
        return _PLACEHOLDER.sub(lambda match: self._values.get(match.group(), match.group()), text)

    def unmask_streamed(self, text: str) -> str:
        """Unmask streamed text, without a placeholder at the end that is not complete."""
        partial = _PLACEHOLDER_START.search(text)
        return self.unmask(text[: partial.start()] if partial else text)


def map_strings(value: Any, swap: Callable[[str], str], *, skip_keys: Collection[str] = ()) -> Any:
    """Apply `swap` to every string in `value`, except under the keys in `skip_keys`."""
    if isinstance(value, str):
        return swap(value)
    if isinstance(value, Mapping):
        return {
            key: item if key in skip_keys else map_strings(item, swap, skip_keys=skip_keys)
            for key, item in value.items()
        }
    if isinstance(value, list | tuple):
        return [map_strings(item, swap, skip_keys=skip_keys) for item in value]
    if isinstance(value, BaseModel):
        return map_strings(value.model_dump(mode="json"), swap, skip_keys=skip_keys)
    return value


# The maskers live as long as the conversation history in the event sink, which also keeps each session.
_sessions: dict[str, PiiMasker] = {}
_sessions_lock = threading.Lock()
_current: ContextVar[PiiMasker | None] = ContextVar("pii_masker", default=None)


@contextmanager
def session_masker(session_id: str) -> Iterator[PiiMasker]:
    """Use the session's masker in the block, also in the tasks and threads it starts."""
    with _sessions_lock:
        masker = _sessions.setdefault(session_id, PiiMasker())
    reset = _current.set(masker)
    try:
        yield masker
    finally:
        _current.reset(reset)


def current_masker() -> PiiMasker:
    """The session's masker. Outside a session, such as in a benchmark, a new masker for one call."""
    return _current.get() or PiiMasker()
