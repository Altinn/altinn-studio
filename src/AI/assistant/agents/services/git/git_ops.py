"""The working copy of one turn: the app files from Designer, in a git repository with no remote."""

import base64
import hashlib
import shutil
import subprocess
import tempfile
from collections.abc import Iterable
from pathlib import Path, PurePosixPath
from typing import TypedDict

WORKING_COPIES = Path(tempfile.gettempdir()) / "altinity_repos"

# Git must keep the bytes as they are. Then a file in the change set, and a
# file that `discard_file_changes` restores, keep the encoding and line endings
# of the developer. The attributes of the app cannot change this rule.
_KEEP_BYTES = "* -text -filter -ident -working-tree-encoding\n"

# The commits stay in the working copy, so the author does not matter.
_IDENTITY = [
    "-c",
    "user.name=Studio Assistant",
    "-c",
    "user.email=assistant@noreply.altinn.studio",
    "-c",
    "commit.gpgsign=false",
]


def unpack(files: Iterable[tuple[str, bytes]], session_id: str) -> tuple[Path, str]:
    """Write the files into a new repository, commit them, and return the folder and the start commit."""
    WORKING_COPIES.mkdir(exist_ok=True)
    repo = Path(tempfile.mkdtemp(prefix=f"{session_id}_", dir=WORKING_COPIES))
    try:
        _git(str(repo), "init", "--quiet")
        (repo / ".git" / "info").mkdir(exist_ok=True)
        (repo / ".git" / "info" / "attributes").write_text(_KEEP_BYTES)
        for path, data in files:
            target = repo.joinpath(*path_parts(path))
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
        # Also the files that match .gitignore: Designer sends only files that
        # the app has, and some apps commit a file that .gitignore matches.
        _git(str(repo), "add", "--all", "--force")
        _git(str(repo), *_IDENTITY, "commit", "--quiet", "--no-verify", "--allow-empty", "-m", "Baseline")
    except BaseException:
        remove(repo)
        raise
    return repo, _git(str(repo), "rev-parse", "HEAD").stdout.strip()


def remove(repo: str | Path) -> None:
    """Delete a working copy that `unpack` made, and leave any other folder."""
    if Path(repo).parent == WORKING_COPIES:
        shutil.rmtree(repo, ignore_errors=True)


def path_parts(path: str) -> tuple[str, ...]:
    """Return the parts of an app file path, or raise `ValueError` for an absolute path, `..` or `.git`."""
    parts = PurePosixPath(path).parts
    if not parts or parts[0] == "/" or ".." in parts or ".git" in parts or "\\" in path:
        raise ValueError(f"Invalid app file path: {path!r}")
    return parts


def exists_at(repo_path: str, commit: str, file_path: str) -> bool:
    """Whether the commit has the file."""
    result = subprocess.run(["git", "cat-file", "-e", f"{commit}:{file_path}"], cwd=repo_path, capture_output=True)
    return result.returncode == 0


def save(repo_path: str, message: str) -> bool:
    """Commit all changes that .gitignore does not match, and return False when nothing changed."""
    _git(repo_path, "add", "--all")
    if _git(repo_path, "diff", "--cached", "--quiet", check=False).returncode == 0:
        return False
    _git(repo_path, *_IDENTITY, "commit", "--quiet", "--no-verify", "-m", message)
    return True


def save_file(repo_path: str, path: str, message: str) -> bool:
    """Commit only this file as it is on the disk, and return False when the last save has this version."""
    if _git(repo_path, "--literal-pathspecs", "diff", "--quiet", "HEAD", "--", path, check=False).returncode == 0:
        return False
    _git(
        repo_path,
        "--literal-pathspecs",
        *_IDENTITY,
        "commit",
        "--quiet",
        "--no-verify",
        "--only",
        "-m",
        message,
        "--",
        path,
    )
    return True


class FileChange(TypedDict):
    """A file of the change set, with the keys that Designer reads."""

    path: str
    # The SHA-256 of the version at the start commit, or None for a new file.
    baseSha256: str | None
    # The saved content as base64, or None for a deleted file.
    dataBase64: str | None


def change_set(repo_path: str, start_commit: str) -> list[FileChange]:
    """Return the files that the saves changed, or raise `subprocess.CalledProcessError`."""
    return [
        FileChange(
            path=path,
            baseSha256=_sha256(_blob(repo_path, start_commit, path)),
            dataBase64=_base64(_blob(repo_path, "HEAD", path)),
        )
        for path in sorted(_paths(repo_path, "diff", "--name-only", "--no-renames", "-z", start_commit, "HEAD"))
    ]


def _blob(repo_path: str, commit: str, path: str) -> bytes | None:
    result = subprocess.run(["git", "cat-file", "blob", f"{commit}:{path}"], cwd=repo_path, capture_output=True)
    return result.stdout if result.returncode == 0 else None


def _sha256(data: bytes | None) -> str | None:
    return None if data is None else hashlib.sha256(data).hexdigest()


def _base64(data: bytes | None) -> str | None:
    return None if data is None else base64.b64encode(data).decode()


def uncommitted_files(repo_path: str) -> list[str]:
    """Return the paths that are different from the last save, and the untracked paths."""
    tracked = _paths(repo_path, "diff", "--name-only", "-z", "HEAD")
    # Also the files that git ignores. A save leaves them out, so they never reach the app.
    untracked = _paths(repo_path, "ls-files", "--others", "-z")
    return sorted(tracked | untracked)


def _git(repo_path: str, *args: str, check: bool = True) -> subprocess.CompletedProcess[str]:
    return subprocess.run(["git", *args], cwd=repo_path, capture_output=True, text=True, check=check)


def _paths(repo_path: str, *args: str) -> set[str]:
    """Run a git command that prints paths with `-z`, and return the paths.

    A file name is a sequence of bytes, and is not always UTF-8. An invalid byte
    becomes U+FFFD, so that a decode error does not stop the run. In text mode,
    `subprocess` changes a carriage return to a line feed. Thus the function
    decodes the bytes itself.
    """
    output = subprocess.run(["git", *args], cwd=repo_path, capture_output=True, check=True).stdout
    return {path for path in output.decode("utf-8", errors="replace").split("\0") if path}
