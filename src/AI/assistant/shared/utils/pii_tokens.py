"""Swaps personal identifiers for tokens before a model call or a trace, and the tokens back after a model call.

The model does not need the identifiers for its task, so the model provider does not get them, and nor does Langfuse.
The model reads «MASKED_EMAIL_1» where the text has an email address. Each session has one store, so a value gets the
same token in every model call and trace of the session. The store swaps a token that the model writes back to its
value before a tool runs with it or the user reads it. A trace never gets the values back. `pii.py` says which
identifiers the store finds.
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

from .pii import find_pii

_TOKEN = re.compile(r"«MASKED_[A-Z_]+_[0-9]+»")
# The end of a text that streams can be the start of a token.
_TOKEN_START = re.compile(r"«[A-Z_0-9]*$")


class PiiTokens:
    """The values of one session, each with its token."""

    def __init__(self) -> None:
        self._tokens: dict[str, str] = {}
        self._values: dict[str, str] = {}
        self._counts: Counter[str] = Counter()
        self._lock = threading.Lock()

    def mask(self, text: str) -> str:
        """Replace each identifier in `text`, and each value that the store already has, with its token.

        The store masks a value that it has also where the detector does not find it, such as a phone number directly
        after a letter. A digit directly before or after the value makes it part of a longer number, which stays.
        """
        with self._lock:
            for match in find_pii(text):
                if match.value not in self._tokens:
                    self._counts[match.category] += 1
                    token = f"«MASKED_{match.category}_{self._counts[match.category]}»"
                    self._tokens[match.value] = token
                    self._values[token] = match.value
            # The longest value first, so a value inside a longer value does not split it.
            for value in sorted(self._tokens, key=len, reverse=True):
                text = re.sub(rf"(?<![0-9]){re.escape(value)}(?![0-9])", self._tokens[value], text)
            return text

    def unmask(self, text: str) -> str:
        """Replace each token in `text` with its value. A token that the store does not have stays."""
        return _TOKEN.sub(lambda match: self._values.get(match.group(), match.group()), text)

    def unmask_streamed(self, text: str) -> str:
        """Unmask the text that a model has streamed so far, without a token at the end that is not complete."""
        partial = _TOKEN_START.search(text)
        return self.unmask(text[: partial.start()] if partial else text)


def map_strings(value: Any, swap: Callable[[str], str], *, skip_keys: Collection[str] = ()) -> Any:
    """Apply `swap` to every string in `value`, also inside mappings, sequences and Pydantic models. The value of a key
    in `skip_keys` stays as it is."""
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


# The stores live as long as the conversation history in the event sink, which also keeps each session.
_sessions: dict[str, PiiTokens] = {}
_sessions_lock = threading.Lock()
_current: ContextVar[PiiTokens | None] = ContextVar("pii_tokens", default=None)


@contextmanager
def session_tokens(session_id: str) -> Iterator[PiiTokens]:
    """Use the store of the session for each model call in the block, also in the tasks and threads it starts."""
    with _sessions_lock:
        tokens = _sessions.setdefault(session_id, PiiTokens())
    reset = _current.set(tokens)
    try:
        yield tokens
    finally:
        _current.reset(reset)


def current_tokens() -> PiiTokens:
    """The store of the current session. Outside a session, such as in a benchmark, a new store for one call."""
    return _current.get() or PiiTokens()
