import asyncio
import uuid

from pydantic import BaseModel

from shared.utils.pii_tokens import PiiTokens, current_tokens, map_strings, session_tokens

# The repository is public, so the test data belongs to no one. test_pii.py says where each value comes from.
NATIONAL_ID = "14035550047"
EMAIL = "kari.nordmann@example.com"
OTHER_EMAIL = "ola.nordmann@example.com"
PHONE = "68051234"


class TestMask:
    def test_replaces_each_identifier_with_a_numbered_token_for_its_category(self):
        masked = PiiTokens().mask(f"Kari, fnr {NATIONAL_ID}, {EMAIL} og {OTHER_EMAIL}")

        assert masked == "Kari, fnr «MASKED_NATIONAL_ID_1», «MASKED_EMAIL_1» og «MASKED_EMAIL_2»"

    def test_an_identifier_inside_an_email_address_is_part_of_the_address(self):
        assert PiiTokens().mask(f"{NATIONAL_ID}@example.com") == "«MASKED_EMAIL_1»"

    def test_a_value_keeps_its_token_in_later_calls(self):
        tokens = PiiTokens()
        tokens.mask(f"Skriv til {EMAIL}")

        assert tokens.mask(f"{OTHER_EMAIL} og {EMAIL}") == "«MASKED_EMAIL_2» og «MASKED_EMAIL_1»"

    def test_a_known_value_is_masked_where_the_detector_does_not_find_it(self):
        # The model can write a token directly after a letter, and the detector finds no phone number there.
        tokens = PiiTokens()
        tokens.mask(f"Ring {PHONE}")

        assert tokens.mask(f"tlf{PHONE}") == "tlf«MASKED_PHONE_1»"

    def test_a_known_value_inside_a_longer_number_stays(self):
        tokens = PiiTokens()
        tokens.mask(f"Ring {PHONE}")

        assert tokens.mask(f"Organisasjonsnummer 9{PHONE}") == f"Organisasjonsnummer 9{PHONE}"

    def test_text_without_identifiers_is_unchanged(self):
        assert PiiTokens().mask("Legg til et felt for navn") == "Legg til et felt for navn"


class TestUnmask:
    def test_restores_the_text(self):
        text = f"Kari, fnr {NATIONAL_ID}, tlf. 68 05 12 34, {EMAIL}"
        tokens = PiiTokens()

        assert tokens.unmask(tokens.mask(text)) == text

    def test_a_token_that_the_store_does_not_have_stays(self):
        tokens = PiiTokens()
        tokens.mask(EMAIL)

        assert tokens.unmask("«MASKED_EMAIL_1» og «MASKED_EMAIL_2»") == f"{EMAIL} og «MASKED_EMAIL_2»"

    def test_streamed_text_holds_back_a_token_that_is_not_complete(self):
        tokens = PiiTokens()
        tokens.mask(EMAIL)

        assert tokens.unmask_streamed("Skriver til «MASKED_EMAIL_") == "Skriver til "
        assert tokens.unmask_streamed("Skriver til «MASKED_EMAIL_1»") == f"Skriver til {EMAIL}"

    def test_streamed_quotation_marks_show_when_they_cannot_start_a_token(self):
        assert PiiTokens().unmask_streamed("Feltet «Navn") == "Feltet «Navn"


class TestMapStrings:
    def test_masks_inside_mappings_lists_and_models(self):
        class Message(BaseModel):
            content: str

        data = {
            "user_goal": f"Bruk {NATIONAL_ID}",
            "history": [{"content": EMAIL}, Message(content=PHONE)],
            "count": 3,
            "flag": None,
        }

        assert map_strings(data, PiiTokens().mask) == {
            "user_goal": "Bruk «MASKED_NATIONAL_ID_1»",
            "history": [{"content": "«MASKED_EMAIL_1»"}, {"content": "«MASKED_PHONE_1»"}],
            "count": 3,
            "flag": None,
        }

    def test_the_value_of_a_skipped_key_stays(self):
        block = {"type": "document", "title": EMAIL, "source": {"data": EMAIL}}

        assert map_strings(block, PiiTokens().mask, skip_keys={"data"}) == {
            "type": "document",
            "title": "«MASKED_EMAIL_1»",
            "source": {"data": EMAIL},
        }


class TestSessions:
    def test_a_session_keeps_its_store_between_runs(self):
        session_id = uuid.uuid4().hex
        with session_tokens(session_id):
            current_tokens().mask(EMAIL)

        with session_tokens(session_id):
            assert current_tokens().unmask("«MASKED_EMAIL_1»") == EMAIL

    def test_sessions_do_not_share_values(self):
        with session_tokens(uuid.uuid4().hex):
            current_tokens().mask(EMAIL)

        with session_tokens(uuid.uuid4().hex):
            assert current_tokens().unmask("«MASKED_EMAIL_1»") == "«MASKED_EMAIL_1»"

    async def test_a_thread_that_the_session_starts_uses_its_store(self):
        with session_tokens(uuid.uuid4().hex) as tokens:
            assert await asyncio.to_thread(current_tokens) is tokens

    def test_outside_a_session_each_call_gets_its_own_store(self):
        assert current_tokens() is not current_tokens()
