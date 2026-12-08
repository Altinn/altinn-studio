# Git and repo

Code: `src/AI/assistant/agents/services/git/git_ops.py`, `src/AI/assistant/agents/services/repo/repo_discovery.py`

Designer sends the files of the developer's working copy in each start request, also the changes that are not committed. `git_ops.unpack` writes them into a new temporary folder for the turn, and commits them as the baseline. The folder has no remote, so the assistant cannot push. Git keeps the bytes of each file as they are, so the change set keeps the line endings and the encoding of the developer. The runner deletes the folder when the turn ends.

`save_changes` commits on top of the baseline. `verify_changes` uses the baseline to find the errors that the turn caused, as [Tools](tools.md) describes. Thus an error from an earlier turn of the session is old.

```mermaid
sequenceDiagram
  participant D as Designer
  participant S as Start route
  participant L as Loop
  D->>S: Start, with the files of the working copy
  S->>S: git_ops.unpack: git init, commit the baseline
  L->>L: save_changes: git commit
  L->>D: POST the change set
```

_Files in, change set out. The change set is the difference between the baseline and the last save._

For each file, the change set has the path, the SHA-256 of the baseline version or null for a new file, and the saved content as base64 or null for a deleted file. Designer writes the change set into the working copy, together with `branch`, the branch that Designer sent in the start request. The hash lets Designer find a file that the developer changed while the assistant worked.

`repo_discovery.py` scans the working copy for `scan_repo`. It finds layout files, model files, text resource files and locales.
