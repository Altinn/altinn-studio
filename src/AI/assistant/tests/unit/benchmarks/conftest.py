"""Helpers shared by the benchmark tests."""

from __future__ import annotations

from langfuse import Evaluation


def comment_of(evaluation: Evaluation) -> str:
    """The comment of an evaluation. Fail when the evaluator wrote no comment."""
    assert evaluation.comment is not None, f"{evaluation.name} has no comment"
    return evaluation.comment


# Words from the code that a developer who does not know the benchmark cannot understand.
INTERNAL_WORDS = (
    "yardstick",
    "instrument",
    "axis",
    "axes",
    "digest",
    "pointer",
    "adopt",
    "pinned",
    "workbench",
    "check id",
    "check_id",
    "holding",
    "moved by one",
    "under test",
    "under-test",
)


def internal_words_in(text: str, extra: tuple[str, ...] = ()) -> list[str]:
    lowered = text.lower()
    return [word for word in INTERNAL_WORDS + extra if word in lowered]
