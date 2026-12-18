"""The working copy of a turn: the files from Designer as the baseline, and the change set of the saves."""

from __future__ import annotations

import base64
import hashlib
import subprocess
from pathlib import Path

import pytest

from agents.services.git import git_ops

# The developer's bytes: a BOM and CRLF, and Latin-1 that is not UTF-8.
LAYOUT = b'\xef\xbb\xbf{\r\n  "data": {}\r\n}'
NOTES = "Prøv".encode("latin-1")
FILES = {
    # Git must not change line endings or encodings, whatever the app's attributes say.
    ".gitattributes": b"* text=auto eol=crlf\n*.txt working-tree-encoding=UTF-16\n",
    ".gitignore": b"bin/\n",
    "App/ui/layouts/Side1.json": LAYOUT,
    "App/notes.txt": NOTES,
    "App/old.json": b"{}",
    # An app can commit a file that .gitignore matches.
    "bin/tracked.dll": b"\x00\x01",
}


@pytest.fixture
def repo(tmp_path: Path, monkeypatch) -> Path:
    monkeypatch.setattr(git_ops, "WORKING_COPIES", tmp_path)
    path, _ = git_ops.unpack(FILES.items(), "session-1")
    return path


def _git(repo: Path, *args: str) -> str:
    return subprocess.run(["git", *args], cwd=repo, check=True, capture_output=True, text=True).stdout.strip()


def _start_commit(repo: Path) -> str:
    return _git(repo, "rev-list", "--max-parents=0", "HEAD")


class TestUnpack:
    def test_the_baseline_has_every_file_as_it_came(self, repo: Path):
        assert git_ops.uncommitted_files(str(repo)) == []
        for path, data in FILES.items():
            assert (repo / path).read_bytes() == data
            assert (
                subprocess.run(["git", "cat-file", "blob", f"HEAD:{path}"], cwd=repo, capture_output=True).stdout
                == data
            )

    def test_the_working_copy_has_no_remote(self, repo: Path):
        assert _git(repo, "remote") == ""

    @pytest.mark.parametrize("path", ["", "../x", "/etc/passwd", ".git/config", "App/.git/x", "App\\x"])
    def test_rejects_a_path_out_of_the_app_and_leaves_nothing(self, tmp_path: Path, monkeypatch, path: str):
        monkeypatch.setattr(git_ops, "WORKING_COPIES", tmp_path)

        with pytest.raises(ValueError, match="Invalid app file path"):
            git_ops.unpack([("App/a.json", b"{}"), (path, b"x")], "session-1")

        assert not list(tmp_path.iterdir())


class TestChangeSet:
    def test_has_the_saved_changes_with_the_baseline_hash(self, repo: Path):
        (repo / "App/ui/layouts/Side1.json").write_bytes(LAYOUT + b"\r\n")
        (repo / "App/new.json").write_bytes(b"[]")
        (repo / "App/old.json").unlink()
        assert git_ops.save(str(repo), "Change the layout")

        changes = git_ops.change_set(str(repo), _start_commit(repo))

        assert changes == [
            {"path": "App/new.json", "baseSha256": None, "dataBase64": base64.b64encode(b"[]").decode()},
            {"path": "App/old.json", "baseSha256": hashlib.sha256(b"{}").hexdigest(), "dataBase64": None},
            {
                "path": "App/ui/layouts/Side1.json",
                "baseSha256": hashlib.sha256(LAYOUT).hexdigest(),
                "dataBase64": base64.b64encode(LAYOUT + b"\r\n").decode(),
            },
        ]

    def test_leaves_out_an_edit_that_is_not_saved(self, repo: Path):
        (repo / "App/old.json").write_bytes(b'{"a": 1}')
        assert git_ops.save(str(repo), "Change old.json")
        (repo / "App/notes.txt").write_bytes(b"not saved")

        changes = git_ops.change_set(str(repo), _start_commit(repo))

        assert [change["path"] for change in changes] == ["App/old.json"]
        assert git_ops.uncommitted_files(str(repo)) == ["App/notes.txt"]

    def test_an_ignored_file_is_never_saved(self, repo: Path):
        (repo / "bin/new.dll").write_bytes(b"\x02")
        (repo / "bin/tracked.dll").write_bytes(b"\x03")

        assert git_ops.save(str(repo), "Build output")

        assert [change["path"] for change in git_ops.change_set(str(repo), _start_commit(repo))] == ["bin/tracked.dll"]
        assert git_ops.uncommitted_files(str(repo)) == ["bin/new.dll"]

    def test_a_save_without_changes_saves_nothing(self, repo: Path):
        assert not git_ops.save(str(repo), "Nothing")
        assert git_ops.change_set(str(repo), _start_commit(repo)) == []


class TestSaveFile:
    def test_commits_only_the_file(self, repo: Path):
        (repo / "App/old.json").write_bytes(b'{"saved": true}')
        (repo / "App/notes.txt").write_bytes(b"unsaved")

        assert git_ops.save_file(str(repo), "App/old.json", "msg")

        assert _git(repo, "show", "HEAD:App/old.json") == '{"saved": true}'
        assert git_ops.uncommitted_files(str(repo)) == ["App/notes.txt"]

    def test_commits_a_deleted_file(self, repo: Path):
        (repo / "App/old.json").unlink()

        assert git_ops.save_file(str(repo), "App/old.json", "msg")

        assert git_ops.change_set(str(repo), _start_commit(repo)) == [
            {"path": "App/old.json", "baseSha256": hashlib.sha256(b"{}").hexdigest(), "dataBase64": None}
        ]

    def test_a_file_that_the_last_save_has_commits_nothing(self, repo: Path):
        head = _git(repo, "rev-parse", "HEAD")

        assert not git_ops.save_file(str(repo), "App/old.json", "msg")
        assert not git_ops.save_file(str(repo), "App/missing.json", "msg")

        assert _git(repo, "rev-parse", "HEAD") == head


def test_remove_deletes_a_working_copy_and_no_other_folder(repo: Path, tmp_path: Path):
    other = tmp_path.parent / f"{tmp_path.name}-other"
    other.mkdir()

    git_ops.remove(repo)
    git_ops.remove(other)

    assert not repo.exists()
    assert other.exists()
