# Runner: request gate, spec and the loop

Code: `src/AI/assistant/agents/graph/`, `src/AI/assistant/agents/workflows/`, `src/AI/assistant/agents/services/decisions/`

## Runner and request gate

`run_once` in `src/AI/assistant/agents/graph/runner.py` opens one Langfuse root span for the run. Then one request gate runs before the steps, in chat mode and in workflow mode. A chat request also reaches the loop, which has the system prompt and can read the repository and the web. The gate is one call to the Azure OpenAI decisions API. A decision model is not a language model: it gives a probability for each question and writes no text. The gate asks if the request is relevant, and asks one question for each safety concern in `questions.py`. The gate reads the same earlier turns that the loop replays, with the same limits. If the call fails, the request stops. Each rejection and each decline goes into the conversation history, so the next turn knows that the gate stopped the request.

```mermaid
flowchart TD
  D["Decisions call, all runs"] --> F{"Failed?"}
  F -- Yes --> U["Reject: gate not available"]
  F -- No --> S{"Safe?"}
  S -- No --> R["Reject: unsafe"]
  S -- Yes --> Q{"Relevant?"}
  Q -- No --> X["Chat: fixed decline. Workflow: reject"]
  Q -- Yes --> G["Run the steps"]
```

_The request gate. The thresholds for safe and relevant are in `gates.py`. An unclear goal goes to the loop. If the loop cannot tell what to change, its reply says what it needs._

```mermaid
flowchart LR
  S(("start")) -->|files| P["spec"]
  S -->|no files| L["agentic_loop"]
  P --> L
  L --> E(("end"))
```

_The steps after the gate. Before each step, the runner checks if the user cancelled the session._

## Spec

**Spec** runs when the request has attachments, in chat mode and in workflow mode. One call to the planner model reads the PDF, image or text file and returns a `FormSpec`. Text files go to the model as text, because Azure OpenAI takes only PDFs as files. This call can take 20 to 90 seconds. If spec fails, the run continues. The loop then gets an instruction to ask the user for the field list.

```mermaid
flowchart TD
  A["PDF, image or text attachments"] --> S["Spec pipeline, planner model"]
  S --> F["FormSpec"]
  F --> W["Wrapped in form_spec tags"]
  W --> P["Loop system prompt"]
```

_From a document to the loop._

A `FormSpec` has pages, a page has fields, and a field can have options. `src/AI/assistant/agents/graph/state.py` defines them.

## Agentic loop node

Code: `src/AI/assistant/agents/graph/nodes/agentic_loop_node.py`

This node prepares the loop and handles the result. It finds the app version (v8 or v9), builds the system prompt and registers the tools. In chat mode it connects the permission broker, so a write tool can ask the user.

Only the model saves edits, with `save_changes`. The node does not save edits for the model. The reason: the answer of the model says what is done. A save after the answer can make the answer wrong.

Only a saved edit goes into the change set. After the loop, the node asks git which edits are not saved. It names these files in the answer, and the run is then not a success. The next turn starts from the files that Designer sends, as [Git and repo](git-and-repo.md) describes.

```mermaid
flowchart TD
  A["Find app version, build prompt and tools"] --> B["run_loop"]
  B --> U{"Are some edits not saved?"}
  U -->|"Yes: name the files in the answer"| C["Send the change set to Designer"]
  U -->|No| C
  C --> E["Send assistant_message with the files that Designer wrote, and done"]
```

_The node steps._

An event bridge changes loop events into events for the user. It sends model text at most once each 100 ms. It changes tool calls into Norwegian status lines with a phase: reading, writing, verifying, committing or thinking.

```mermaid
flowchart LR
  L["run_loop events"] --> B["Event bridge"]
  B -->|text_delta| C["assistant_message_chunk"]
  B -->|tool_call| S["status with label and phase"]
  C --> K["EventSink"]
  S --> K
```

_The event bridge. A `tool_use_id` lets the frontend replace a placeholder line in place._

The final message can also have these fields:

- `filesChanged` lists the files that Designer wrote from the change set, which [Git and repo](git-and-repo.md) describes. If Designer wrote nothing, it says why, and the answer ends with a sentence that tells the user. If Designer does not take the change set, the answer says that the app does not have the changes. A cancelled turn sends no change set, so its changes do not go into the app. [System context](../2-system-context.md#changes-come-back) says how Designer gets the change set.
- `attachmentInstructionFlagged` tells Designer to show the injection warning.
