"""`discard_file_changes`: reset one file to the user's version, or delete a file that the turn made."""

from __future__ import annotations

import asyncio
import posixpath
import subprocess
from pathlib import Path

from pydantic import BaseModel, ConfigDict, Field

from agents.core.tool import LoopContext, ToolResult, WriteTool
from agents.services.git import git_ops

from .utils.repo_files import PathError, mark_unread, resolve_repo_path


class DiscardFileChangesArgs(BaseModel):
    model_config = ConfigDict(extra="forbid")
    path: str = Field(min_length=1, description="Repo-relative path to reset.")


class DiscardFileChangesTool(WriteTool[DiscardFileChangesArgs]):
    name = "discard_file_changes"
    description = (
        "Reset ONE file back to the version the user had before this "
        "request, also if you saved it.  Use when an `edit_file` or "
        "`write_file` introduced something you can't easily fix with another "
        "edit and you'd rather start that file over.  Deletes a file that "
        "the user did not have.\n\n"
        "DOES NOT roll back other files you've changed in this session — it "
        "is deliberately surgical.  If you need to start the whole task "
        "over, call this once per touched file.\n\n"
        "The file is also removed from the session's `read_set`, so you'll "
        "need to `read_file` it again before further edits."
    )
    input_schema = DiscardFileChangesArgs
    is_concurrency_safe = False

    async def run(self, args: DiscardFileChangesArgs, ctx: LoopContext) -> ToolResult:
        try:
            resolve_repo_path(ctx.repo_path, args.path)
        except PathError as exc:
            return ToolResult(content=str(exc), is_error=True)
        try:
            deleted = await asyncio.to_thread(_discard, ctx.repo_path, ctx.start_commit_or_head, args.path)
        except subprocess.CalledProcessError as exc:
            return ToolResult(
                content=f"Discard failed: {exc.stderr.strip() or exc}",
                is_error=True,
            )
        except OSError as exc:
            return ToolResult(content=f"Discard failed: {exc}", is_error=True)
        _forget_file(ctx, args.path)
        if deleted:
            return ToolResult(content=f"Deleted {args.path}: the user did not have this file.")
        return ToolResult(content=f"Reset {args.path} to the user's version.")


def _discard(repo_path: str, start_commit: str, rel_path: str) -> bool:
    """Reset the file to the start commit and save it, and return True if this deleted the file."""
    # Git does not find `App//a.json` at the start commit, and would delete the file.
    path = posixpath.normpath(rel_path)
    deleted = _restore(repo_path, start_commit, path)
    git_ops.save_file(repo_path, path, f"Discard the changes to {path}")
    return deleted


def _restore(repo_path: str, start_commit: str, rel_path: str) -> bool:
    file = Path(repo_path) / rel_path
    # For a path that is not at the start commit and not on the disk, the model gets the error from git.
    if git_ops.exists_at(repo_path, start_commit, rel_path) or not file.is_file():
        _git(repo_path, "checkout", start_commit, "--", rel_path)
        return False
    # A saved file is in the index. Without `--force`, git refuses a file
    # that changed again after the save.
    _git(repo_path, "rm", "--cached", "--force", "--quiet", "--ignore-unmatch", "--", rel_path)
    file.unlink()
    return True


def _git(repo_path: str, *args: str) -> None:
    subprocess.run(["git", *args], cwd=repo_path, check=True, capture_output=True, text=True)


def _forget_file(ctx: LoopContext, rel_path: str) -> None:
    """Drop the file from all tracking sets.

    Its in-memory state is no longer "the version we modified" nor "the
    version we read", and its prior verification badge no longer applies.
    """
    for tracking_key in ("changed_files", "verified_files"):
        (ctx.extras.get(tracking_key) or set()).discard(rel_path)
    mark_unread(ctx, rel_path)
