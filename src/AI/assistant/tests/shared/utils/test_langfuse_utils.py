import os
import subprocess
import sys
import uuid
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import MagicMock, patch

from opentelemetry.sdk.trace import TracerProvider
from opentelemetry.sdk.trace.export import SimpleSpanProcessor
from opentelemetry.sdk.trace.export.in_memory_span_exporter import InMemorySpanExporter

from shared.config import get_config
from shared.utils import langfuse_utils
from shared.utils.langfuse_utils import (
    _PropagatedAttributesProcessor,
    delete_score,
    get_trace_developer,
    propagate_span_attributes,
)
from shared.utils.pii_masking import session_masker


def _client_with_root(*rows):
    client = MagicMock()
    client.api.observations.get_many.return_value = SimpleNamespace(data=list(rows))
    return client


class TestGetTraceDeveloper:
    def test_reads_the_developer_from_the_root_observation(self):
        client = _client_with_root(SimpleNamespace(metadata={"developer": "ola"}))
        with patch.object(langfuse_utils, "get_langfuse_client", return_value=client):
            assert get_trace_developer("trace-1") == "ola"

        kwargs = client.api.observations.get_many.call_args.kwargs
        assert kwargs["trace_id"] == "trace-1"
        assert kwargs["is_root_observation"] is True
        assert "metadata" in kwargs["fields"].split(",")

    def test_a_trace_without_a_root_observation_has_no_developer(self):
        with patch.object(langfuse_utils, "get_langfuse_client", return_value=_client_with_root()):
            assert get_trace_developer("trace-1") is None

    def test_a_failed_lookup_has_no_developer(self):
        client = MagicMock()
        client.api.observations.get_many.side_effect = RuntimeError("unavailable")
        with patch.object(langfuse_utils, "get_langfuse_client", return_value=client):
            assert get_trace_developer("trace-1") is None


class TestDeleteScore:
    def test_deletes_through_the_scores_api(self):
        client = MagicMock()
        with (
            patch.object(langfuse_utils, "get_langfuse_client", return_value=client),
            patch.object(langfuse_utils, "config", SimpleNamespace(LANGFUSE_ENABLED=True)),
        ):
            delete_score("trace-1:user_feedback")

        client.api.scores.delete.assert_called_once_with("trace-1:user_feedback")


class TestMaskPersonalData:
    def test_the_client_masks_each_observation(self):
        settings = SimpleNamespace(
            LANGFUSE_ENABLED=True,
            LANGFUSE_SECRET_KEY="sk-lf-test",
            LANGFUSE_PUBLIC_KEY="pk-lf-test",
            LANGFUSE_HOST="https://langfuse.example",
            LANGFUSE_RELEASE="test",
            LANGFUSE_ENVIRONMENT="test",
        )
        with (
            patch.object(langfuse_utils, "Langfuse") as langfuse,
            patch.object(langfuse_utils, "config", settings),
            patch.object(langfuse_utils, "_initialized", False),
            patch.object(langfuse_utils, "_client", None),
            patch("opentelemetry.trace.set_tracer_provider"),
        ):
            langfuse_utils.init_langfuse()

        mask = langfuse.call_args.kwargs["mask"]
        assert mask(data={"user_goal": "Ring 68051234"}) == {"user_goal": "Ring «MASKED_PHONE_1»"}

    def test_a_trace_has_the_placeholders_that_the_model_calls_of_the_session_have(self):
        with session_masker(uuid.uuid4().hex) as masker:
            masker.mask("kari.nordmann@example.com")

            masked = langfuse_utils.mask_personal_data(data={"output": "68051234, kari.nordmann@example.com"})

        assert masked == {"output": "«MASKED_PHONE_1», «MASKED_EMAIL_1»"}


class TestPropagateSpanAttributes:
    def _tracer(self):
        exporter = InMemorySpanExporter()
        provider = TracerProvider()
        provider.add_span_processor(_PropagatedAttributesProcessor())
        provider.add_span_processor(SimpleSpanProcessor(exporter))
        return provider.get_tracer("test"), exporter

    def test_every_span_started_inside_the_block_gets_the_attributes(self):
        tracer, exporter = self._tracer()
        with (
            tracer.start_as_current_span("root"),
            propagate_span_attributes({"k": "v"}),
            tracer.start_as_current_span("child"),
            tracer.start_as_current_span("grandchild"),
        ):
            pass

        spans = {span.name: span.attributes or {} for span in exporter.get_finished_spans()}
        assert spans["child"]["k"] == "v"
        assert spans["grandchild"]["k"] == "v"
        assert "k" not in spans["root"], "the root started before the block"

    def test_spans_after_the_block_do_not_get_them(self):
        tracer, exporter = self._tracer()
        with propagate_span_attributes({"k": "v"}):
            pass
        with tracer.start_as_current_span("after"):
            pass

        assert "k" not in (exporter.get_finished_spans()[0].attributes or {})


def test_a_client_the_sdk_builds_itself_reaches_the_assistants_langfuse():
    """llm_client asks the SDK for a client even when init_langfuse() failed, and the SDK
    builds it from the environment, which an old .env can point at cloud.langfuse.com.
    It runs in its own process, because a client serves every later get_client() call."""
    stale = {"LANGFUSE_BASE_URL": "https://cloud.langfuse.com", "LANGFUSE_HOST": "https://cloud.langfuse.com"}
    script = (
        "import shared.config\n"
        "from langfuse import Langfuse\n"
        "print(Langfuse(public_key='pk-lf-test', secret_key='sk-lf-test', tracing_enabled=False)._base_url)"
    )

    result = subprocess.run(
        [sys.executable, "-c", script],
        cwd=Path(__file__).resolve().parents[3],
        env={**os.environ, **stale},
        capture_output=True,
        text=True,
        check=True,
    )

    assert result.stdout.strip() == get_config().LANGFUSE_HOST
