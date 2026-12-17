"""What a run ran against."""

from __future__ import annotations

import hashlib
import json
import os
import subprocess
from collections.abc import Callable
from dataclasses import asdict, dataclass, field
from datetime import UTC, date, datetime
from pathlib import Path

ASSISTANT_ROOT = Path(__file__).resolve().parents[1]

SETTING_WORDS: dict[str, str] = {
    "code": "assistant code",
    "environment": "environment",
    "models": "models",
    "sampling": "sampling settings",
    "prompts": "Langfuse prompts",
    "system_prompt": "system prompt",
    "tools": "tools and skills",
    "dataset": "test data",
    "evaluators": "scoring code",
    "judge": "judge model",
}

# Runs in Langfuse, local runs and BASELINE.json files from before the rename use the old names.
OLD_NAMES = {
    "actor_prompt": "system_prompt",
    "axes": "settings",
    "check_id": "run_id",
    "check_label": "run_label",
    "under_test": "changed_settings",
}

NOT_RECORDED = "not recorded"


def renamed(values: dict) -> dict:
    """Give the keys of older data their current names."""
    return {OLD_NAMES.get(key, key): value for key, value in values.items()}


def setting_text(value: object) -> str:
    """Write a setting as one line of text."""
    if value is None:
        return NOT_RECORDED
    if isinstance(value, dict):
        return ", ".join(f"{k} {v}" for k, v in sorted(value.items())) or NOT_RECORDED
    return str(value)


# code is deliberately not blocking.
BLOCKING_SETTINGS = (
    "environment",
    "prompts",
    "system_prompt",
    "tools",
    "dataset",
    "evaluators",
    "judge",
)

ENVIRONMENTS = ("local", "dev", "prod", "ci")

# The system_prompt hash uses this session date. With the real date, the hash changes every day.
HASH_SESSION_DATE = date(2000, 1, 1)

LIVE_ROLES = ("actor", "planner", "decision")


def _git(*args: str) -> str | None:
    try:
        out = subprocess.run(
            ("git", *args),
            cwd=ASSISTANT_ROOT,
            capture_output=True,
            text=True,
            timeout=10,
            check=False,
        )
    except OSError, subprocess.SubprocessError:
        return None
    return out.stdout.strip() if out.returncode == 0 else None


@dataclass(frozen=True)
class Code:
    commit: str | None
    branch: str | None
    dirty: bool

    def __str__(self) -> str:
        if not self.commit:
            return "unknown"
        return f"{self.commit[:7]} {'dirty' if self.dirty else 'clean'}"


@dataclass(frozen=True)
class Provenance:
    """The state a run ran against. Compared setting by setting, never as a whole."""

    recorded_at: str
    environment: str
    code: Code
    models: dict[str, str]
    sampling: dict[str, str]
    prompts: dict[str, int]
    system_prompt: str | None
    tools: str | None
    dataset: str | None
    evaluators: dict[str, int]
    judge: str | None
    notes: tuple[str, ...] = field(default_factory=tuple)

    def setting(self, name: str) -> object:
        if name == "code":
            return str(self.code)
        return getattr(self, name)

    def settings(self) -> dict[str, object]:
        return {
            "code": str(self.code),
            "environment": self.environment,
            "models": self.models,
            "sampling": self.sampling,
            "prompts": self.prompts,
            "system_prompt": self.system_prompt,
            "tools": self.tools,
            "dataset": self.dataset,
            "evaluators": self.evaluators,
            "judge": self.judge,
        }

    def differs_from(self, other: Provenance) -> tuple[str, ...]:
        return tuple(name for name, value in self.settings().items() if other.settings()[name] != value)

    def missing(self) -> tuple[str, ...]:
        """Settings we could not collect. An unrecorded setting is not a matching one."""
        return tuple(name for name, value in self.settings().items() if value in (None, {}, ""))

    def never_collected(self) -> tuple[str, ...]:
        """Settings with no value at all. An empty dict is a collected, empty answer."""
        return tuple(name for name, value in self.settings().items() if value is None)

    def to_dict(self) -> dict:
        data = asdict(self)
        data["code"] = asdict(self.code)
        return data

    @classmethod
    def from_dict(cls, data: dict) -> Provenance:
        payload = renamed(data)
        payload["code"] = Code(**payload["code"])
        payload["notes"] = tuple(payload.get("notes") or ())
        return cls(**payload)

    def as_langfuse_metadata(self) -> dict[str, str]:
        """Langfuse run metadata is a flat string map, so nested settings are encoded."""
        flat: dict[str, str] = {
            "environment": self.environment,
            "code": str(self.code),
            "system_prompt": self.system_prompt or "unknown",
            "tools": self.tools or "unknown",
            "dataset": self.dataset or "unknown",
            "judge": self.judge or "none",
            "recorded_at": self.recorded_at,
        }
        for name in ("models", "sampling", "prompts", "evaluators"):
            value = getattr(self, name)
            flat[name] = json.dumps(value, sort_keys=True) if value else "unknown"
        return flat


def _code() -> Code:
    commit = _git("rev-parse", "HEAD")
    branch = _git("rev-parse", "--abbrev-ref", "HEAD")
    status = _git("status", "--porcelain", "--", ".")
    return Code(commit=commit, branch=branch, dirty=bool(status))


def _models_and_sampling() -> tuple[dict[str, str], dict[str, str]]:
    from shared.config import base_config

    resolved = base_config.resolved_role_models()
    models = {role: resolved[role] for role in LIVE_ROLES if role in resolved}
    config = base_config.BaseConfig
    sampling = {
        # The live knob for the gpt reasoning models, which the gates run on.
        "reasoning_effort": _sampling_value(config.LLM_REASONING_EFFORT),
    }
    return models, sampling


def _sampling_value(value: object) -> str:
    """Unset means the model's own default, which is a real setting, not a hole."""
    return "model default" if value is None else str(value)


def _hash_system_prompt() -> str:
    """Hash the system prompt of the actor, for each app version and each session mode.

    The hash uses the output of `build_system_prompt`, so each section and template counts.
    The session values are fixed placeholders, because the real values change in each session.
    """
    from agents.altinn.app_version import APP_VERSION_PROFILES
    from agents.core.context import SessionContext, build_system_prompt
    from agents.core.skills import discover_skills, format_skill_listing

    skill_listing = format_skill_listing(discover_skills())
    prompts = [
        build_system_prompt(
            SessionContext(
                # If these values change, the hash changes and no longer matches BASELINE.json.
                session_id="digest-session",
                repo_path="digest-repo",
                user_goal="digest-goal",
                allow_app_changes=allow_app_changes,
                form_spec_summary="digest-form-spec",
                today=HASH_SESSION_DATE,
                app_version_profile=profile,
            ),
            skill_listing=skill_listing,
        )
        for profile in APP_VERSION_PROFILES
        for allow_app_changes in (True, False)
    ]
    payload = "\n\n".join(prompts).encode()
    return hashlib.sha256(payload).hexdigest()[:12]


def _hash_tools() -> str:
    """Hash each tool schema that the actor gets, and every file that the skill tool can return."""
    from agents.core.skills import discover_skills
    from agents.graph.nodes.agentic_loop_node import _build_registry

    skills = discover_skills()
    schema = _build_registry(skills).to_schema()
    skill_files = {
        skill.name: {path: skill.load_file(path) for path in ("SKILL.md", *skill.linked_files())} for skill in skills
    }
    payload = json.dumps({"schema": schema, "skills": skill_files}, sort_keys=True).encode()
    return hashlib.sha256(payload).hexdigest()[:12]


HASHERS: dict[str, Callable[[], str]] = {
    "system_prompt": _hash_system_prompt,
    "tools": _hash_tools,
}


def hashes(*, on_failure: Callable[[str, Exception], None] | None = None) -> dict[str, str | None]:
    """Hash the settings that do not need a run. A None value means that the hash failed."""
    measured: dict[str, str | None] = {}
    for setting, hash_setting in HASHERS.items():
        try:
            measured[setting] = hash_setting()
        except Exception as error:
            measured[setting] = None
            if on_failure:
                on_failure(setting, error)
    return measured


def _environment() -> str:
    declared = os.getenv("BENCHMARK_ENVIRONMENT")
    if declared in ENVIRONMENTS:
        return declared
    if os.getenv("GITHUB_ACTIONS"):
        return "ci"
    return "local"


def collect(
    *,
    prompts: dict[str, int] | None = None,
    dataset: str | None = None,
    evaluators: dict[str, int] | None = None,
    judge: str | None = None,
    agent_models: dict[str, str] | None = None,
) -> Provenance:
    """Everything knowable without a network call, plus what the caller knows."""
    models, sampling = _models_and_sampling()
    agent_models = agent_models or {}
    agent_roles = tuple(sorted(r for r in agent_models if r in LIVE_ROLES))
    if agent_roles:
        models = {**models, **{r: agent_models[r] for r in agent_roles}}
    measured = hashes()
    provenance = Provenance(
        recorded_at=datetime.now(UTC).isoformat(timespec="seconds"),
        environment=_environment(),
        code=_code(),
        models=models,
        sampling=sampling,
        prompts=prompts or {},
        system_prompt=measured["system_prompt"],
        tools=measured["tools"],
        dataset=dataset,
        evaluators=evaluators or {},
        judge=judge,
    )
    notes = []
    missing = provenance.missing()
    if missing:
        notes.append(f"settings not recorded: {', '.join(missing)}")
    if agent_roles:
        notes.append(
            f"models setting for {', '.join(agent_roles)} came from the agent that built the app, not this checkout"
        )
    if notes:
        provenance = Provenance(
            **{
                **provenance.to_dict(),
                "code": provenance.code,
                "notes": tuple(notes),
            }
        )
    return provenance


NEW_BASELINE_SETTINGS = ("prompts", "system_prompt", "tools", "dataset", "evaluators")


def blocking_differences(left: Provenance, right: Provenance, changed_settings: tuple[str, ...]) -> tuple[str, ...]:
    """Settings that differ, or that neither run recorded, and were not declared as the change."""
    suspect = set(left.differs_from(right)) | set(unverifiable(left, right))
    return tuple(a for a in BLOCKING_SETTINGS if a in suspect and a not in changed_settings)


def unverifiable(left: Provenance, right: Provenance) -> tuple[str, ...]:
    """Blocking settings one side never recorded, so equality was never established."""
    blind = set(left.never_collected()) | set(right.never_collected())
    return tuple(a for a in BLOCKING_SETTINGS if a in blind)


def remedy(blocking: tuple[str, ...], unrecorded: tuple[str, ...] = ()) -> tuple[str, ...]:
    """What to do when settings block a comparison. `unrecorded` are the ones that a run did not record."""
    different = [s for s in blocking if s not in unrecorded]
    missing = [s for s in blocking if s in unrecorded]
    lines: list[str] = []
    if different:
        lines.append("Different in the two runs: " + ", ".join(SETTING_WORDS[s] for s in different) + ".")
    if missing:
        lines.append("Not recorded by one of the runs: " + ", ".join(SETTING_WORDS[s] for s in missing) + ".")
    if any(s in NEW_BASELINE_SETTINGS for s in blocking):
        lines.append("The scores of the baseline do not compare with the scores of this run.")
        if "dataset" in different:
            lines.append(
                "If this run left out evals, such as the end-to-end evals, run the check with `--include-e2e`."
            )
        lines.append(
            "If your change or a change on main changed these settings, record a new baseline in your pull request."
        )
        lines.append("`python -m benchmarks.runner impact` shows the steps.")
    if "environment" in different:
        lines.append("The two runs are from different environments. Run both in the same environment.")
    if "judge" in different:
        lines.append(
            "The judge model is different, so its scores do not compare. Run the baseline again with the new judge model."
        )
    lines.append(
        "If you changed a setting on purpose and want to compare anyway, add `"
        + " ".join(f"--changed {s}" for s in blocking)
        + "`."
    )
    return tuple(lines)
