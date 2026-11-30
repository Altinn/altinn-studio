import pytest
from pydantic import BaseModel

from shared.utils.pii import PiiCategory, find_pii, redact, redact_text

# The repository is public, so the person numbers have birth dates in 1855: no living person has them.
NATIONAL_ID = "14035550047"
D_NUMBER = "54035550030"
TENOR_NATIONAL_ID = "14835550002"
TENOR_D_NUMBER = "54835550187"
ACCOUNT_NUMBER = "8601.11.17947"


def _categories(text: str) -> list[tuple[PiiCategory, str]]:
    return [(m.category, m.value) for m in find_pii(text)]


class TestPersonNumbers:
    @pytest.mark.parametrize("value", [NATIONAL_ID, "140355 50047"])
    def test_finds_a_national_identity_number(self, value):
        assert _categories(f"fnr {value}.") == [(PiiCategory.NATIONAL_ID, value)]

    def test_finds_a_d_number(self):
        assert _categories(f"D-nummer: {D_NUMBER}") == [(PiiCategory.D_NUMBER, D_NUMBER)]

    @pytest.mark.parametrize("value", [TENOR_NATIONAL_ID, TENOR_D_NUMBER])
    def test_lets_synthetic_tenor_numbers_through(self, value):
        assert find_pii(f"Testbruker {value}") == []

    @pytest.mark.parametrize(
        "value",
        [
            "14035550048",  # wrong second check digit
            "14035550057",  # wrong first check digit
            "1403555004",  # ten digits
            "140355500470",  # twelve digits
        ],
    )
    def test_ignores_numbers_that_are_not_valid(self, value):
        assert find_pii(value) == []


class TestOtherIdentifiers:
    def test_finds_an_account_number(self):
        assert _categories(f"Kontonummer {ACCOUNT_NUMBER}") == [(PiiCategory.ACCOUNT_NUMBER, ACCOUNT_NUMBER)]

    def test_finds_an_email_address(self):
        assert _categories("Skriv til kari.nordmann@example.no.") == [(PiiCategory.EMAIL, "kari.nordmann@example.no")]

    @pytest.mark.parametrize("value", ["+47 912 34 567", "0047 91234567", "912 34 567", "91 23 45 67", "91234567"])
    def test_finds_a_phone_number(self, value):
        assert _categories(f"Ring {value} i dag") == [(PiiCategory.PHONE, value)]

    @pytest.mark.parametrize(
        "text",
        [
            "Organisasjonsnummer 991825827",
            "Saksnummer 2024/12345",
            "commit 3f91234567a0c2",
            "session 91234567-e89b-12d3-a456-426614174000",
            "maxSize 12345678",
        ],
    )
    def test_ignores_numbers_in_other_tokens(self, text):
        assert find_pii(text) == []


class TestRedact:
    def test_replaces_each_identifier_with_its_category(self):
        text = f"Kari, fnr {NATIONAL_ID}, kari.nordmann@example.no, tlf. 912 34 567"

        assert redact_text(text) == "Kari, fnr «REDACTED_NATIONAL_ID», «REDACTED_EMAIL», tlf. «REDACTED_PHONE»"

    def test_an_identifier_inside_an_email_address_is_part_of_the_address(self):
        assert redact_text(f"{NATIONAL_ID}@example.no") == "«REDACTED_EMAIL»"

    def test_redacts_inside_mappings_lists_and_models(self):
        class Message(BaseModel):
            content: str

        data = {
            "user_goal": f"Bruk {NATIONAL_ID}",
            "history": [{"content": "kari.nordmann@example.no"}, Message(content="91234567")],
            "count": 3,
            "flag": None,
        }

        assert redact(data) == {
            "user_goal": "Bruk «REDACTED_NATIONAL_ID»",
            "history": [{"content": "«REDACTED_EMAIL»"}, {"content": "«REDACTED_PHONE»"}],
            "count": 3,
            "flag": None,
        }
