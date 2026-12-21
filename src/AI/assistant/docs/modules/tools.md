# Tools

Code: `src/AI/assistant/agents/core/tool.py`, `src/AI/assistant/agents/core/registry.py`, `src/AI/assistant/agents/core/tools/`

Each tool is a class with a name, a description, a Pydantic input schema and a `run` method. A tool that changes the app inherits `WriteTool`. This base class refuses the call when the session is read-only, and marks the refusal as one the user can lift. Each tool does one small step, so the result is on disk at once, and an error points to one thing to correct. The loop node registers the tools in `_internal_tools()` in `src/AI/assistant/agents/graph/nodes/agentic_loop_node.py`.

| Tool                     | Job                                                 | Parallel | Needs write mode |
| ------------------------ | --------------------------------------------------- | -------- | ---------------- |
| `scan_repo`              | List layouts, models, text resources and locales    | Yes      | No               |
| `read_file`              | Read one file, or one part of a long file           | Yes      | No               |
| `edit_file`              | Replace one string in one file                      | No       | Yes              |
| `write_file`             | Make or replace a whole file                        | No       | Yes              |
| `discard_file_changes`   | Reset one file to the user's version                | No       | Yes              |
| `verify_changes`         | Validate all changed files                          | Yes      | Yes              |
| `save_changes`           | Save the changes for Designer                       | No       | Yes              |
| `skill`                  | Load the full text of one skill                     | Yes      | No               |
| `altinn_layout_props`    | Get the allowed properties of a component type      | Yes      | No               |
| `altinn_policy_subjects` | Look up the access packages and roles Studio offers | Yes      | No               |
| `altinn_datamodel_sync`  | Make XSD and C# from a JSON Schema model            | No       | Yes              |
| `web_fetch`              | Get a page from the Altinn docs hosts only          | Yes      | No               |

The loop cuts every tool result at a fixed size, and the model cannot get the cut text back. So `read_file`, `web_fetch` and `skill` return long text in parts. Each part ends with a note that tells the model which lines it has not read, and how to read them. `write_file` refuses to replace a file that the model has read only part of. [`text_parts.py`](../../agents/core/tools/utils/text_parts.py) explains why.

`web_fetch` lists each page in the chat with its browser URL, also when the model read it as Markdown. If the model searched the docs index in the session and the index lists the page, the title comes from the index. If not, the title comes from the page: the HTML title, or the heading on the first line of the Markdown. A page without a title gets the last part of its URL. The index itself is not a source.

There is no automatic rollback. The model undoes a change with `discard_file_changes`, one file at a time. For a file that the turn made, the tool deletes the file. When a save holds another version of the file, the tool saves the user's version, so the change set leaves the file out. The file tools refuse absolute paths and `..`, so the model cannot leave the repository. They also refuse paths in the `.git` folder, as Designer's file APIs do. `edit_file` and `write_file` refuse to change an existing file that the model did not read first. If `edit_file` does not find the exact text, it tries again and ignores the whitespace around punctuation. They save a valid `.json` file in the format that Studio uses, with two-space indentation. `altinn_datamodel_sync` gets the files from the Designer API at `DESIGNER_BASE_URL`. The model must read a file that this tool wrote again before it changes the file. `altinn_policy_subjects` gets the lists of Studio's policy editor from the same API, without an API key.

```mermaid
flowchart LR
  R["read_file"] --> W["edit_file or write_file"]
  W --> V["verify_changes"]
  V --> C["save_changes"]
```

_The usual write path. The system prompt tells the model to follow it._

```mermaid
flowchart TD
  W["edit or write"] -->|add path| CH["changed_files"]
  W -->|remove path| VF["verified_files"]
  V["verify_changes passes"] -->|add path| VF
  CH --> G{"changed minus verified is empty?"}
  VF --> G
```

_The save gate. `save_changes` refuses if a changed file is not verified after its last edit._

```mermaid
flowchart LR
  F["Changed file"] --> L["Layout JSON: schema check"]
  F --> T["Text resource: resource rules"]
  F --> J["Other JSON: parse check"]
  F --> O["Other files: no check"]
```

_How `verify_changes` picks a validator. It also checks text keys, and gives a warning for a new page without navigation._

`verify_changes` stops a save only for the errors that the turn caused, so the old errors in an app do not stop a correct change. The text resource check and the text key check return each error as a finding: a rule, a location and a message. `verify_changes` does the same checks on the files at the [baseline](git-and-repo.md), not at `HEAD`. The reason: after a save, `HEAD` has the errors of the turn. A finding that the baseline also has is old. It goes into `old_errors`, and the system prompt tells the model to offer a correction. The other checks stop the save for each error in a changed file.

The location is the name of the item that has the error, for example a text resource ID. A position does not work, because it changes when the turn adds a text above it.

An old JSON syntax error in a changed text resource file also stops the save. The parser stops at the error, so `verify_changes` cannot compare the findings. After the correction, each error in the file is new.
