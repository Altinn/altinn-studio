import asyncio
import uuid

from pydantic import BaseModel

from shared.utils.pii_masking import PiiMasker, current_masker, map_strings, session_masker

# The repository is public, so the values are made up. test_pii_detection.py says where each comes from.
NATIONAL_ID = "14035550047"
EMAIL = "kari.nordmann@example.com"
OTHER_EMAIL = "ola.nordmann@example.com"
PHONE = "68051234"


class TestMask:
    def test_replaces_each_identifier_with_a_numbered_placeholder_for_its_category(self):
        masked = PiiMasker().mask(f"Kari, fnr {NATIONAL_ID}, {EMAIL} og {OTHER_EMAIL}")

        assert masked == "Kari, fnr MASKED_NATIONAL_ID_1, MASKED_EMAIL_1 og MASKED_EMAIL_2"

    def test_an_identifier_inside_an_email_address_is_part_of_the_address(self):
        assert PiiMasker().mask(f"{NATIONAL_ID}@example.com") == "MASKED_EMAIL_1"

    def test_a_value_keeps_its_placeholder_in_later_calls(self):
        masker = PiiMasker()
        masker.mask(f"Skriv til {EMAIL}")

        assert masker.mask(f"{OTHER_EMAIL} og {EMAIL}") == "MASKED_EMAIL_2 og MASKED_EMAIL_1"

    def test_a_known_value_is_masked_where_the_detector_does_not_find_it(self):
        # The model can write a placeholder directly after a letter, and the detector finds no phone number there.
        masker = PiiMasker()
        masker.mask(f"Ring {PHONE}")

        assert masker.mask(f"tlf{PHONE}") == "tlfMASKED_PHONE_1"

    def test_a_known_value_inside_a_longer_number_stays(self):
        masker = PiiMasker()
        masker.mask(f"Ring {PHONE}")

        assert masker.mask(f"Organisasjonsnummer 9{PHONE}") == f"Organisasjonsnummer 9{PHONE}"

    def test_text_without_identifiers_is_unchanged(self):
        assert PiiMasker().mask("Legg til et felt for navn") == "Legg til et felt for navn"


class TestUnmask:
    def test_restores_the_text(self):
        text = f"Kari, fnr {NATIONAL_ID}, tlf. 68 05 12 34, {EMAIL}"
        masker = PiiMasker()

        assert masker.unmask(masker.mask(text)) == text

    def test_a_placeholder_that_the_masker_does_not_have_stays(self):
        masker = PiiMasker()
        masker.mask(EMAIL)

        assert (
            masker.unmask("MASKED_EMAIL_1, MASKED_EMAIL_2 og MASKED_EMAIL_12")
            == f"{EMAIL}, MASKED_EMAIL_2 og MASKED_EMAIL_12"
        )

    def test_a_placeholder_after_a_letter_or_in_quotation_marks_is_unmasked(self):
        masker = PiiMasker()
        masker.mask(f"Ring {PHONE}")

        assert masker.unmask("tlfMASKED_PHONE_1 og «MASKED_PHONE_1»") == f"tlf{PHONE} og «{PHONE}»"

    def test_streamed_text_holds_back_a_placeholder_that_is_not_complete(self):
        masker = PiiMasker()
        masker.mask(EMAIL)

        assert masker.unmask_streamed("Skriver til MASK") == "Skriver til "
        assert masker.unmask_streamed("Skriver til MASKED_EMAIL_1") == "Skriver til "
        assert masker.unmask_streamed("Skriver til MASKED_EMAIL_1.") == f"Skriver til {EMAIL}."

    def test_streamed_quotation_marks_show(self):
        assert PiiMasker().unmask_streamed("Feltet «NAVN") == "Feltet «NAVN"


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

        assert map_strings(data, PiiMasker().mask) == {
            "user_goal": "Bruk MASKED_NATIONAL_ID_1",
            "history": [{"content": "MASKED_EMAIL_1"}, {"content": "MASKED_PHONE_1"}],
            "count": 3,
            "flag": None,
        }

    def test_the_value_of_a_skipped_key_stays(self):
        block = {"type": "document", "title": EMAIL, "source": {"data": EMAIL}}

        assert map_strings(block, PiiMasker().mask, skip_keys={"data"}) == {
            "type": "document",
            "title": "MASKED_EMAIL_1",
            "source": {"data": EMAIL},
        }


class TestSessions:
    def test_a_session_keeps_its_masker_between_runs(self):
        session_id = uuid.uuid4().hex
        with session_masker(session_id):
            current_masker().mask(EMAIL)

        with session_masker(session_id):
            assert current_masker().unmask("MASKED_EMAIL_1") == EMAIL

    def test_sessions_do_not_share_values(self):
        with session_masker(uuid.uuid4().hex):
            current_masker().mask(EMAIL)

        with session_masker(uuid.uuid4().hex):
            assert current_masker().unmask("MASKED_EMAIL_1") == "MASKED_EMAIL_1"

    async def test_a_thread_that_the_session_starts_uses_its_masker(self):
        with session_masker(uuid.uuid4().hex) as masker:
            assert await asyncio.to_thread(current_masker) is masker

    def test_outside_a_session_each_call_gets_its_own_masker(self):
        assert current_masker() is not current_masker()
