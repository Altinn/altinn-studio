"""The planner's remaining call site: spec extraction."""

from __future__ import annotations

import json
import re
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from langfuse import Evaluation

from .experiment import ItemEvaluator

ASSETS_DIR = Path(__file__).parent / "assets"

LABEL_MATCH_CHARS = 24


def _first_json_object(text: str) -> dict[str, Any] | None:
    match = re.search(r"\{.*\}", text or "", re.S)
    if not match:
        return None
    try:
        parsed = json.loads(match.group(0))
    except json.JSONDecodeError:
        return None
    return parsed if isinstance(parsed, dict) else None


def spec_labels(spec: dict[str, Any]) -> list[str]:
    return [str(field.get("label") or "") for page in spec.get("pages") or [] for field in page.get("fields") or []]


def _shortened(label: str) -> str:
    return " ".join(label.lower().split())[:LABEL_MATCH_CHARS]


def spec_parses(*, output: Any = None, expected_output: Any = None, **_: Any) -> list[Evaluation]:
    """Did the extraction return a usable FormSpec."""
    if not (expected_output or {}).get("labels"):
        return []
    spec = (output or {}).get("spec") if isinstance(output, dict) else None
    missing = [] if spec else ["not JSON"]
    if spec:
        missing = [key for key in ("title", "pages") if key not in spec]
        if not spec_labels(spec):
            missing.append("no fields in any page")
    return [
        Evaluation(
            name="spec_parses",
            value=0.0 if missing else 1.0,
            data_type="BOOLEAN",
            comment="; ".join(missing) if missing else "a usable spec",
        )
    ]


def spec_label_coverage(*, output: Any = None, expected_output: Any = None, **_: Any) -> list[Evaluation]:
    """How much of the form it actually found."""
    expected = (expected_output or {}).get("labels")
    if not expected:
        return []
    spec = (output or {}).get("spec") if isinstance(output, dict) else None
    if not spec:
        return [
            Evaluation(
                name="spec_label_coverage",
                value=0.0,
                data_type="NUMERIC",
                comment="no spec to inspect",
            )
        ]
    found = [_shortened(label) for label in spec_labels(spec)]
    missing = [label for label in expected if not any(_shortened(label) in f or f in _shortened(label) for f in found)]
    return [
        Evaluation(
            name="spec_label_coverage",
            value=round((len(expected) - len(missing)) / len(expected), 4),
            data_type="NUMERIC",
            comment=f"{len(expected) - len(missing)}/{len(expected)} known labels found"
            + (f"; missing e.g. {missing[:3]}" if missing else ""),
        )
    ]


def spec_field_count(*, output: Any = None, expected_output: Any = None, **_: Any) -> list[Evaluation]:
    """Roughly the right number of fields, not exactly. Headings and paragraphs vary by run, so they do not count."""
    expected = (expected_output or {}).get("field_count")
    if not expected:
        return []
    spec = (output or {}).get("spec") if isinstance(output, dict) else None
    fields = [field for page in (spec or {}).get("pages") or [] for field in page.get("fields") or []]
    actual = sum(field.get("field_type") not in ("header", "paragraph") for field in fields)
    ratio = actual / expected if expected else 0
    return [
        Evaluation(
            name="spec_field_count",
            value=round(min(ratio, 2.0), 4),
            data_type="NUMERIC",
            comment=f"{actual} fields against {expected} known"
            + (" (well above, check for invented fields)" if ratio > 1.4 else ""),
        )
    ]


ITEM_EVALUATORS: list[ItemEvaluator] = [
    spec_parses,
    spec_label_coverage,
    spec_field_count,
]


@dataclass
class PlannerTask:
    """One planner call: the published prompt, the production user message, and the
    attachment when the item names one."""

    prompt_name: str
    model: str
    user_template: str | None = None

    async def __call__(self, *, item: Any, **_: Any) -> dict[str, Any]:
        from agents.core.llm_adapter import Generation
        from agents.prompts.loader import get_prompt_with_langfuse, render_template
        from agents.workflows.spec.pipeline import GENERATION_NAME

        from .agent_task import item_field
        from .generation import adapter_for

        item_input = item_field(item, "input") or {}
        system_prompt, lf_prompt = get_prompt_with_langfuse(self.prompt_name)
        user_prompt = (
            render_template(self.user_template, **item_input["template_vars"])
            if self.user_template
            else item_input["user_message"]
        )

        text = await adapter_for(self.model).complete(
            system_prompt,
            user_prompt,
            attachments=_attachments(item_input.get("attachments") or []),
            generation=Generation(name=GENERATION_NAME, role="planner", prompt=lf_prompt),
        )
        return {"text": text, "spec": _first_json_object(text), "model": self.model}


def _attachments(names: list[str]) -> list[Any]:
    """The PDFs an item names, read from `assets/`."""
    import base64
    import mimetypes

    from shared.models import AgentAttachment

    built = []
    for name in names:
        path = ASSETS_DIR / name
        if not path.is_file():
            raise FileNotFoundError(
                f"{name!r} is not in {ASSETS_DIR}. Spec extraction needs the file, so the asset has to be present."
            )
        data = path.read_bytes()
        built.append(
            AgentAttachment(
                name=name,
                mime_type=mimetypes.guess_type(name)[0] or "application/pdf",
                size=len(data),
                path=path,
                data_base64=base64.b64encode(data).decode(),
            )
        )
    return built


SCORE_NAMES = (
    "spec_field_count",
    "spec_label_coverage",
    "spec_parses",
)
