import pytest
from pydantic import BaseModel

from shared.utils.pii import PiiCategory, find_pii, redact, redact_text

# The repository is public, so the test data belongs to no one. The person numbers have birth dates in 1855, the
# Norwegian phone numbers are in the range that Nkom keeps for film and TV (68 05 xx xx), the foreign ones in the ranges
# that Ofcom and the NANP keep for drama (020 7946 0xxx, 555-01xx), and example.com and .example are reserved.
NATIONAL_ID = "14035550047"
D_NUMBER = "54035550030"
TENOR_NATIONAL_ID = "14835550002"


def _matches(text: str) -> list[tuple[PiiCategory, str]]:
    return [(match.category, match.value) for match in find_pii(text)]


class TestPersonNumbers:
    @pytest.mark.parametrize("value", [NATIONAL_ID, "140355 50047", "140355-50047"])
    def test_finds_a_national_identity_number(self, value):
        assert _matches(f"fnr {value}.") == [(PiiCategory.NATIONAL_ID, value)]

    def test_finds_a_d_number(self):
        assert _matches(f"D-nummer: {D_NUMBER}") == [(PiiCategory.D_NUMBER, D_NUMBER)]

    def test_lets_synthetic_tenor_numbers_through(self):
        assert find_pii(f"Testbruker {TENOR_NATIONAL_ID}") == []

    @pytest.mark.parametrize(
        "value",
        [
            "14035550048",  # wrong second check digit
            "14035550057",  # wrong first check digit
            "32035550010",  # day 32
            "1403555004",  # ten digits
            "140355500470",  # twelve digits
            f"3.{NATIONAL_ID}",  # decimal number
        ],
    )
    def test_ignores_numbers_that_are_not_valid(self, value):
        assert find_pii(value) == []


class TestOtherIdentifiers:
    @pytest.mark.parametrize("value", ["kari.nordmann@example.com", "kåre.ødegård@example.com", "post@bø.example"])
    def test_finds_an_email_address(self, value):
        assert _matches(f"Skriv til {value}.") == [(PiiCategory.EMAIL, value)]

    @pytest.mark.parametrize(
        "value",
        [
            "+47 68 05 12 34",
            "0047 68051234",
            "680 51 234",
            "68051234",
            "+44 (0)20 7946 0123",
            "0044 20 7946 0123",
            "+1 202-555-0123",
        ],
    )
    def test_finds_a_phone_number(self, value):
        assert _matches(f"Ring {value} i dag") == [(PiiCategory.PHONE, value)]

    @pytest.mark.parametrize(
        "text",
        [
            "Organisasjonsnummer 991825827",
            "commit 3f68051234a0c2",
            "session 68051234-e89b-12d3-a456-426614174000",
            "ref-68051234",
            'xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL"',
            "2024-01-01T12:00:00+01:00",
            "maxSize 12345678",
        ],
    )
    def test_ignores_numbers_in_other_tokens(self, text):
        assert find_pii(text) == []


class TestRedact:
    def test_replaces_each_identifier_with_its_category(self):
        text = f"Kari, fnr {NATIONAL_ID}, kari.nordmann@example.com, tlf. 68 05 12 34"

        assert redact_text(text) == "Kari, fnr «REDACTED_NATIONAL_ID», «REDACTED_EMAIL», tlf. «REDACTED_PHONE»"

    def test_an_identifier_inside_an_email_address_is_part_of_the_address(self):
        assert redact_text(f"{NATIONAL_ID}@example.com") == "«REDACTED_EMAIL»"

    def test_redacts_inside_mappings_lists_and_models(self):
        class Message(BaseModel):
            content: str

        data = {
            "user_goal": f"Bruk {NATIONAL_ID}",
            "history": [{"content": "kari.nordmann@example.com"}, Message(content="68051234")],
            "count": 3,
            "flag": None,
        }

        assert redact(data) == {
            "user_goal": "Bruk «REDACTED_NATIONAL_ID»",
            "history": [{"content": "«REDACTED_EMAIL»"}, {"content": "«REDACTED_PHONE»"}],
            "count": 3,
            "flag": None,
        }
