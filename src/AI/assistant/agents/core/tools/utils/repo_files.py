"""Path safety and read/change tracking shared by the file tools.

Read-before-write is enforced: the model cannot edit or overwrite an
existing file it hasn't read.  This forces a "stabilize state, then
modify" rhythm to prevent blind retries.
"""

from __future__ import annotations

from pathlib import Path

from agents.core.tool import LoopContext

from .text_parts import forget_reads


class PathError(Exception):
    """Raised when a repo-relative path is unsafe or invalid."""


def resolve_repo_path(repo_path: str, rel_path: str) -> Path:
    """Resolve `rel_path` under `repo_path`, refusing escapes and the git folder.

    The model only ever names repo-relative paths.  We reject absolute
    paths and any `..` segments outright so a confused or adversarial
    model can't reach the host filesystem.  The git folder belongs to git,
    as in Designer's file APIs.  We check the resolved path, so a link
    into the git folder is refused too.
    """
    if not rel_path:
        raise PathError("path is required.")
    candidate = Path(rel_path)
    if candidate.is_absolute():
        raise PathError(f"Absolute paths are not allowed: {rel_path!r}.")
    if any(part == ".." for part in candidate.parts):
        raise PathError(f"Parent-directory references are not allowed: {rel_path!r}.")
    full = (Path(repo_path) / candidate).resolve()
    repo_root = Path(repo_path).resolve()
    try:
        relative = full.relative_to(repo_root)
    except ValueError as exc:
        raise PathError(f"Path escapes the repo: {rel_path!r}.") from exc
    if any(part.lower() == ".git" for part in relative.parts):
        raise PathError(f"Paths in the git folder are not allowed: {rel_path!r}.")
    return full


def file_key(rel_path: str) -> str:
    """The key of a repository file in the record of read lines (`text_parts`)."""
    return f"file:{rel_path}"


def mark_read(ctx: LoopContext, rel_path: str) -> None:
    read_set: set[str] = ctx.extras.setdefault("read_set", set())
    read_set.add(rel_path)


def mark_unread(ctx: LoopContext, rel_path: str) -> None:
    read_set = ctx.extras.get("read_set")
    if read_set is not None:
        read_set.discard(rel_path)
    forget_reads(ctx, file_key(rel_path))


def mark_changed(ctx: LoopContext, rel_path: str) -> None:
    changed: set[str] = ctx.extras.setdefault("changed_files", set())
    changed.add(rel_path)
    # A re-edited file needs to be re-verified before commit.  Drop any
    # prior verification badge so commit_session_branch's gate triggers
    # again after this write.
    (ctx.extras.get("verified_files") or set()).discard(rel_path)


def is_read(ctx: LoopContext, rel_path: str) -> bool:
    return rel_path in (ctx.extras.get("read_set") or set())
