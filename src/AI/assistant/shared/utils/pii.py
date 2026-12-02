"""Finds and masks personal identifiers in text.

It finds Norwegian national identity numbers (fødselsnummer) and D-numbers by
their check digits, and email addresses and phone numbers by their pattern.
Tenor adds 80 to the month of its synthetic test numbers. They are not personal
data, so they pass unmasked.
"""

from __future__ import annotations

import re
from bisect import bisect_left
from collections.abc import Callable, Collection, Mapping
from dataclasses import dataclass
from enum import StrEnum
from itertools import chain
from typing import Any

from pydantic import BaseModel


class PiiCategory(StrEnum):
    NATIONAL_ID = "NATIONAL_ID"
    D_NUMBER = "D_NUMBER"
    EMAIL = "EMAIL"
    PHONE = "PHONE"


@dataclass(frozen=True)
class PiiMatch:
    category: PiiCategory
    start: int
    end: int
    value: str


# A national identity number is the birth date (DDMMYY), a three-digit individual number and two
# check digits. Each check digit comes from the digits before it: multiply each digit by its
# weight, add the products, and take 11 minus the sum modulo 11. The first check digit uses
# _PERSON_WEIGHTS_1 on digits 1 to 9, the second uses _PERSON_WEIGHTS_2 on digits 1 to 10.
_PERSON_WEIGHTS_1 = (3, 7, 6, 1, 8, 9, 4, 5, 2)
_PERSON_WEIGHTS_2 = (5, 4, 3, 2, 7, 6, 5, 4, 3, 2)

# A D-number adds 40 to the day.
_DAYS = range(1, 32)
_D_NUMBER_DAYS = range(41, 72)
_MONTHS = range(1, 13)

# Digits inside a longer token, such as a commit hash, are not an identifier. So each pattern
# rejects a match with a letter, digit or underscore (\w) directly before it, and the number
# patterns also one with such a character directly after it. The phone patterns also reject a
# hyphen or slash on either side, as in a UUID or the URL path /BPMN/20100524/MODEL. The person
# number and international phone patterns reject a period before, as in a decimal number or the
# amount 500.001-1.000.000.
_PERSON_NUMBER = re.compile(r"(?<![\w.])[0-9]{6}[\s-]?[0-9]{5}(?!\w)")
# A number with a country code after + or 00: 8 to 15 digits in all, the most that E.164 allows.
# A space, period, hyphen or parenthesis may come between the digits, as in +1 (202) 555-0123,
# +1 202.555.0123 and +44 (0)20 7946 0123.
_INTERNATIONAL_PHONE = re.compile(
    r"(?<![\w+./-])(?:\+|00)[1-9](?:(?:[\s.-]?\(|\)[\s.-]?|[\s.-])?[0-9]){7,14}(?![\w/-])"
)
# A Norwegian number without the country code has 8 digits and starts with 2 to 9.
_NORWEGIAN_PHONE = re.compile(
    r"(?<![\w+/-])"
    r"(?:[2-9][0-9]{7}|[2-9][0-9]{2}[\s-][0-9]{2}[\s-][0-9]{3}|[2-9][0-9][\s-][0-9]{2}[\s-][0-9]{2}[\s-][0-9]{2})"
    r"(?![\w/-])"
)
_EMAIL = re.compile(r"(?<![\w.%+-])[\w.%+-]+@[\w-]{1,63}(?:\.[\w-]{1,63}){0,8}\.[^\W\d_]{2,24}")


def _check_digit(digits: list[int], weights: tuple[int, ...]) -> int:
    """The check digit for the weighted digits. It is 10 for a number that is never issued, which no digit matches."""
    return (11 - sum(weight * digit for weight, digit in zip(weights, digits, strict=False)) % 11) % 11


def _person_number_category(value: str) -> PiiCategory | None:
    digits = [int(char) for char in value if char.isdigit()]
    if [_check_digit(digits, _PERSON_WEIGHTS_1), _check_digit(digits, _PERSON_WEIGHTS_2)] != digits[-2:]:
        return None
    day, month = int(value[:2]), int(value[2:4])
    if month not in _MONTHS:
        return None
    if day in _DAYS:
        return PiiCategory.NATIONAL_ID
    if day in _D_NUMBER_DAYS:
        return PiiCategory.D_NUMBER
    return None


def find_pii(text: str) -> list[PiiMatch]:
    """Return the identifiers in `text`, in order, without overlaps. The match found first wins an overlap."""
    found: list[PiiMatch] = []

    def add(category: PiiCategory, match: re.Match[str]) -> None:
        # `found` stays sorted and without overlaps, so only the neighbors of the new match can overlap it.
        index = bisect_left(found, match.start(), key=lambda pii: pii.start)
        if index > 0 and found[index - 1].end > match.start():
            return
        if index < len(found) and found[index].start < match.end():
            return
        found.insert(index, PiiMatch(category, match.start(), match.end(), match.group()))

    for match in _EMAIL.finditer(text):
        add(PiiCategory.EMAIL, match)
    for match in _PERSON_NUMBER.finditer(text):
        category = _person_number_category(match.group())
        if category:
            add(category, match)
    for match in chain(_INTERNATIONAL_PHONE.finditer(text), _NORWEGIAN_PHONE.finditer(text)):
        add(PiiCategory.PHONE, match)
    return found


def mask_text(text: str) -> str:
    """Replace each identifier in `text` with its category, such as «MASKED_EMAIL»."""
    parts: list[str] = []
    last = 0
    for match in find_pii(text):
        parts.append(text[last : match.start])
        parts.append(f"«MASKED_{match.category}»")
        last = match.end
    parts.append(text[last:])
    return "".join(parts)


def mask_value(value: Any) -> Any:
    """Mask every string in `value`, also inside mappings, sequences and Pydantic models."""
    return map_strings(value, mask_text)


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
