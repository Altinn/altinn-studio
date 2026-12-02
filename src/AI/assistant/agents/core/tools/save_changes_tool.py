"""`save_changes`: commit the edits in the working copy of the turn.

The working copy has no remote. When the turn ends, the final message carries
the saved changes to Designer, which writes them into the developer's app.

The tool requires `ctx.allow_app_changes`.
"""

from __future__ import annotations

import posixpath
import subprocess

from pydantic import BaseModel, ConfigDict, Field

from agents.core.tool import LoopContext, ToolResult, WriteTool
from agents.services.git import git_ops

from .utils.repo_files import mark_changed


def _unverified_changed_files(ctx: LoopContext) -> set[str]:
    """Return changed files that haven't been verified since their last edit.

    `verify_changes` populates `ctx.extras["verified_files"]` on success;
    `mark_changed` removes a file from that set on every write so a
    re-edit invalidates its prior badge.  The gate is simply
    `changed_files - verified_files`.
    """
    changed: set[str] = ctx.extras.get("changed_files") or set()
    verified: set[str] = ctx.extras.get("verified_files") or set()
    return changed - verified


def _track_uncommitted_files(ctx: LoopContext) -> None:
    """Add each file that git shows as not saved to the changed files.

    A save takes all files in the working tree, and each must pass
    `verify_changes`. A write that fails part of the way can change a file
    that the tools did not record.
    """
    recorded = {posixpath.normpath(path) for path in ctx.extras.get("changed_files") or set()}
    for path in git_ops.uncommitted_files(ctx.repo_path):
        if path not in recorded:
            mark_changed(ctx, path)


class SaveChangesArgs(BaseModel):
    model_config = ConfigDict(extra="forbid")
    message: str = Field(
        description="One line that says what changed and why, not how.",
        min_length=1,
    )


class SaveChangesTool(WriteTool[SaveChangesArgs]):
    name = "save_changes"
    description = (
        "Save all changes on disk.  When you finish, the saved changes go into "
        "the user's app in Altinn Studio, where the user reviews them and "
        "decides whether to commit them.  A change that is not saved when you "
        "finish is dropped.  You can save more than once.\n\n"
        "PRECONDITION: `verify_changes` has passed for the current change set.  "
        "Don't save failing patches.\n\n"
        "FAILURE MODES:\n"
        "  - Nothing to save: no file changed since the last save.  Probably "
        "you already saved the changes — check your earlier tool results."
    )
    input_schema = SaveChangesArgs
    is_concurrency_safe = False

    async def run(self, args: SaveChangesArgs, ctx: LoopContext) -> ToolResult:
        try:
            _track_uncommitted_files(ctx)
        except (OSError, subprocess.SubprocessError) as exc:
            return ToolResult(content=f"Save failed: git cannot read the working tree: {exc}", is_error=True)
        unverified = _unverified_changed_files(ctx)
        if unverified:
            return ToolResult(
                content=(
                    "Refusing to save: the following changed files have not "
                    "been verified since their last edit — run `verify_changes` "
                    f"first, then retry: {sorted(unverified)}"
                ),
                is_error=True,
            )

        try:
            saved = git_ops.save(ctx.repo_path, args.message)
        except (OSError, subprocess.SubprocessError) as exc:
            return ToolResult(content=f"Save failed: {exc}", is_error=True)
        if not saved:
            return ToolResult(content="Nothing to save — no file changed since the last save.", is_error=True)
        return ToolResult(content="Saved.  The changes go into the user's app when you finish.")
