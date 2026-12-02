"""The working copy of one turn: the app files from Designer, in a git repository with no remote.

The first commit holds the files as Designer sent them. It is the baseline of
the turn. `save` commits on top of it, and the change set is the difference
between the baseline and the last save.
"""

import base64
import hashlib
import shutil
import subprocess
import tempfile
from collections.abc import Iterable
from pathlib import Path, PurePosixPath

WORKING_COPIES = Path(tempfile.gettempdir()) / "altinity_repos"

# Git must keep the bytes as they are. Then a file in the change set, and a
# file that `discard_file_changes` restores, keep the encoding and line endings
# of the developer. The attributes of the app cannot change this rule.
_KEEP_BYTES = "* -text -filter -ident -working-tree-encoding\n"

# The commits stay in the working copy, so the author does not matter.
_IDENTITY = ["-c", "user.name=Altinity Agent", "-c", "user.email=agent@altinn.studio", "-c", "commit.gpgsign=false"]


def unpack(files: Iterable[tuple[str, bytes]], session_id: str) -> tuple[Path, str]:
    """Write the files into a new repository, and commit them as the baseline.

    Return the folder and the baseline commit. Raise `ValueError` for an
    invalid path, see `path_parts`.
    """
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
    """The parts of an app file path. Raise `ValueError` for a path that is absolute, goes up, or is in `.git`."""
    parts = PurePosixPath(path).parts
    if not parts or parts[0] == "/" or ".." in parts or ".git" in parts or "\\" in path:
        raise ValueError(f"Invalid app file path: {path!r}")
    return parts


def head_commit(repo_path: str) -> str | None:
    """The full hash of HEAD, or None when the repository has no commits."""
    result = subprocess.run(
        ["git", "rev-parse", "--verify", "--quiet", "HEAD^{commit}"],
        cwd=repo_path,
        capture_output=True,
        text=True,
    )
    return result.stdout.strip() if result.returncode == 0 else None


def exists_at(repo_path: str, commit: str, file_path: str) -> bool:
    """Whether the commit has the file."""
    result = subprocess.run(["git", "cat-file", "-e", f"{commit}:{file_path}"], cwd=repo_path, capture_output=True)
    return result.returncode == 0


def save(repo_path: str, message: str) -> bool:
    """Commit all changes that .gitignore does not match. Return False when nothing changed."""
    _git(repo_path, "add", "--all")
    if _git(repo_path, "diff", "--cached", "--quiet", check=False).returncode == 0:
        return False
    _git(repo_path, *_IDENTITY, "commit", "--quiet", "--no-verify", "-m", message)
    return True


def change_set(repo_path: str, baseline: str) -> list[dict]:
    """The files that the saves changed, for Designer.

    For each file: the path, the SHA-256 of the baseline version, or None for a
    new file, and the saved content as base64, or None for a deleted file.
    Raise `subprocess.CalledProcessError` if git cannot read the repository.
    """
    return [
        {
            "path": path,
            "baseSha256": _sha256(_blob(repo_path, baseline, path)),
            "dataBase64": _base64(_blob(repo_path, "HEAD", path)),
        }
        for path in sorted(_paths(repo_path, "diff", "--name-only", "--no-renames", "-z", baseline, "HEAD"))
    ]


def _blob(repo_path: str, commit: str, path: str) -> bytes | None:
    result = subprocess.run(["git", "cat-file", "blob", f"{commit}:{path}"], cwd=repo_path, capture_output=True)
    return result.stdout if result.returncode == 0 else None


def _sha256(data: bytes | None) -> str | None:
    return None if data is None else hashlib.sha256(data).hexdigest()


def _base64(data: bytes | None) -> str | None:
    return None if data is None else base64.b64encode(data).decode()


def uncommitted_files(repo_path: str) -> list[str]:
    """Return the paths that are different from the last save, and the untracked paths.

    The untracked paths include the files that git ignores. A save leaves out
    such a file, so it never reaches the app. Raise
    `subprocess.CalledProcessError` if `repo_path` is not a git repository.
    """
    tracked = _paths(repo_path, "diff", "--name-only", "-z", "HEAD")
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
