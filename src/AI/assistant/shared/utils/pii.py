"""Finds and masks personal identifiers in text.

It finds Norwegian national identity numbers (fødselsnummer), D-numbers and
account numbers by their check digits, and email addresses and Norwegian phone
numbers by their pattern. Synthetic test numbers from Tenor, whose month is
increased by 80, are not personal data, so they pass unmasked.
"""

from __future__ import annotations

import re
from collections.abc import Mapping
from dataclasses import dataclass
from enum import StrEnum
from typing import Any

from pydantic import BaseModel


class PiiCategory(StrEnum):
    NATIONAL_ID = "NATIONAL_ID"
    D_NUMBER = "D_NUMBER"
    ACCOUNT_NUMBER = "ACCOUNT_NUMBER"
    EMAIL = "EMAIL"
    PHONE = "PHONE"


@dataclass(frozen=True)
class PiiMatch:
    category: PiiCategory
    start: int
    end: int
    value: str


_PERSON_WEIGHTS_1 = (3, 7, 6, 1, 8, 9, 4, 5, 2)
_MOD11_WEIGHTS = (5, 4, 3, 2, 7, 6, 5, 4, 3, 2)

# The neighbor checks keep a match out of longer tokens, such as hashes and UUIDs.
_ELEVEN_DIGITS = re.compile(r"(?<![\w.])(?:[0-9]{6} ?[0-9]{5}|[0-9]{4}[ .][0-9]{2}[ .][0-9]{5})(?!\w)")
_PHONE = re.compile(
    r"(?<![\w+-])(?:(?:\+|00)47[\s-]?)?"
    r"(?:[2-9][0-9]{7}|[2-9][0-9]{2}[\s-][0-9]{2}[\s-][0-9]{3}|[2-9][0-9][\s-][0-9]{2}[\s-][0-9]{2}[\s-][0-9]{2})"
    r"(?![\w-])"
)
_EMAIL = re.compile(
    r"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9-]{1,63}(?:\.[A-Za-z0-9-]{1,63}){0,8}\.[A-Za-z]{2,24}"
)


def _check_digit(digits: list[int], weights: tuple[int, ...]) -> int | None:
    rest = 11 - sum(w * d for w, d in zip(weights, digits, strict=False)) % 11
    if rest == 11:
        return 0
    return None if rest == 10 else rest


def _has_person_check_digits(digits: list[int]) -> bool:
    return _check_digit(digits, _PERSON_WEIGHTS_1) == digits[9] and _check_digit(digits, _MOD11_WEIGHTS) == digits[10]


def _classify_eleven_digits(value: str) -> PiiCategory | None:
    digits = [int(c) for c in value if c.isdigit()]
    if _has_person_check_digits(digits):
        day = digits[0] * 10 + digits[1]
        month = digits[2] * 10 + digits[3]
        is_day = 1 <= day <= 31 or 41 <= day <= 71
        if is_day and 81 <= month <= 92:
            return None
        if is_day and (1 <= month <= 12 or 41 <= month <= 52):
            return PiiCategory.NATIONAL_ID if day <= 31 else PiiCategory.D_NUMBER
    if _check_digit(digits, _MOD11_WEIGHTS) == digits[10]:
        return PiiCategory.ACCOUNT_NUMBER
    return None


def find_pii(text: str) -> list[PiiMatch]:
    """Return the identifiers in `text`, in order, without overlaps."""
    found: list[PiiMatch] = []

    def add(category: PiiCategory, m: re.Match[str]) -> None:
        if not any(m.start() < f.end and f.start < m.end() for f in found):
            found.append(PiiMatch(category, m.start(), m.end(), m.group()))

    for m in _EMAIL.finditer(text):
        add(PiiCategory.EMAIL, m)
    for m in _ELEVEN_DIGITS.finditer(text):
        category = _classify_eleven_digits(m.group())
        if category:
            add(category, m)
    for m in _PHONE.finditer(text):
        add(PiiCategory.PHONE, m)
    return sorted(found, key=lambda f: f.start)


def redact_text(text: str) -> str:
    """Replace each identifier in `text` with its category, such as «REDACTED_EMAIL»."""
    parts: list[str] = []
    last = 0
    for match in find_pii(text):
        parts.append(text[last : match.start])
        parts.append(f"«REDACTED_{match.category}»")
        last = match.end
    parts.append(text[last:])
    return "".join(parts)


def redact(value: Any) -> Any:
    """Redact every string in `value`, also inside mappings, sequences and Pydantic models."""
    if isinstance(value, str):
        return redact_text(value)
    if isinstance(value, Mapping):
        return {key: redact(item) for key, item in value.items()}
    if isinstance(value, list | tuple):
        return [redact(item) for item in value]
    if isinstance(value, BaseModel):
        return redact(value.model_dump(mode="json"))
    return value
