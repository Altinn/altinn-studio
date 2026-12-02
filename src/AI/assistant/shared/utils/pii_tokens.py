"""Swaps personal identifiers for tokens before a model call, and the tokens back after it.

The model reads «EMAIL_1» where the text has an email address. Each session has one store, so a value gets the same
token in every model call of the session. A token that the model writes becomes the value again before a tool runs
with it or the user reads it. `pii.py` says which identifiers the store finds.
"""

from __future__ import annotations

import re
import threading
from collections import Counter
from collections.abc import Iterator
from contextlib import contextmanager
from contextvars import ContextVar

from .pii import find_pii

_TOKEN = re.compile(r"«[A-Z_]+_[0-9]+»")
# The end of a text that streams can be the start of a token.
_TOKEN_START = re.compile(r"«[A-Z_0-9]*$")


class PiiTokens:
    """The values of one session, each with its token."""

    def __init__(self) -> None:
        self._tokens: dict[str, str] = {}
        self._values: dict[str, str] = {}
        self._counts: Counter[str] = Counter()
        self._known: re.Pattern[str] | None = None
        self._lock = threading.Lock()

    def mask(self, text: str) -> str:
        """Replace each identifier in `text`, and each value that the store already has, with its token.

        A value is masked also where the detector does not find it, such as a phone number directly after a letter.
        """
        with self._lock:
            for match in find_pii(text):
                if match.value not in self._tokens:
                    self._counts[match.category] += 1
                    token = f"«{match.category}_{self._counts[match.category]}»"
                    self._tokens[match.value] = token
                    self._values[token] = match.value
                    self._known = None
            if not self._tokens:
                return text
            if self._known is None:
                # The longest value first, so a value inside a longer value does not split it.
                values = sorted(self._tokens, key=len, reverse=True)
                self._known = re.compile("|".join(re.escape(value) for value in values))
            return self._known.sub(lambda match: self._tokens[match.group()], text)

    def unmask(self, text: str) -> str:
        """Replace each token in `text` with its value. A token that the store does not have stays."""
        return _TOKEN.sub(lambda match: self._values.get(match.group(), match.group()), text)

    def unmask_streamed(self, text: str) -> str:
        """Unmask the text that a model has streamed so far, without a token at the end that is not complete."""
        partial = _TOKEN_START.search(text)
        return self.unmask(text[: partial.start()] if partial else text)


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
