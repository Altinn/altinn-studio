"""Which run is the baseline."""

from __future__ import annotations

import json
from dataclasses import asdict, dataclass
from pathlib import Path

from benchmarks.provenance import renamed, setting_text

PATH = Path(__file__).parent / "BASELINE.json"

BASELINE_COMMAND = 'python -m benchmarks.runner baseline <run id> --why "<reason>"'


@dataclass(frozen=True)
class BaselineRecord:
    run_id: str
    label: str
    recorded_at: str
    why: str
    settings: dict[str, str]

    def to_json(self) -> str:
        return json.dumps(asdict(self), indent=2, sort_keys=True) + "\n"


def read(*, path: Path | None = None) -> BaselineRecord | None:
    target = path or PATH
    if not target.exists():
        return None
    data = renamed(json.loads(target.read_text(encoding="utf-8")))
    run_id = data["run_id"]
    return BaselineRecord(
        run_id=run_id,
        label=data.get("label", run_id),
        recorded_at=data.get("recorded_at", ""),
        why=data.get("why", ""),
        settings=renamed(data.get("settings") or {}),
    )


def write(record: BaselineRecord, *, path: Path | None = None) -> Path:
    target = path or PATH
    target.write_text(record.to_json(), encoding="utf-8")
    return target


def from_run(run, why: str) -> BaselineRecord:
    """Make the record of a run, with its settings, so that a later change to a setting shows."""
    assert why.strip(), "a baseline must have a reason"
    return BaselineRecord(
        run_id=run.name,
        label=run.label,
        recorded_at=run.provenance.recorded_at,
        why=why.strip(),
        settings={k: setting_text(v) for k, v in run.provenance.settings().items()},
    )
