# Level 1: User view

_How does the user see and use the service?_

The user does not see the assistant service directly. The user opens the assistant page of an app in Altinn Studio Designer. During the beta, only selected service owners get access. A backend check (`CanUseAiAssistantEvaluator`) controls this list.

The page has three columns:

- **Threads** ("Tråder"). Each thread is one conversation. The thread id is also the session id in the assistant service.
- **Messages**. The user writes a request here. The user can attach PDF, Markdown or text files, or images, for example a paper form.
- **Tool column**. It shows a preview of the app, or a file browser.

```mermaid
flowchart LR
  T["Thread column"] --- M["Message column"] --- P["Tool column: preview or files"]
```

_The three columns of the assistant page._

Under the input field there is a switch: "Tillat endringer" (allow changes). The switch selects one of two modes:

- **Switch off: chat mode.** The assistant answers questions about Altinn and about the app. It does not change files. If an answer needs a change, the assistant shows a permission prompt in the chat. If the user accepts, the session changes to workflow mode.
- **Switch on: workflow mode.** The assistant changes the app files and validates the changes. Designer writes them into the app as changes that the user has not shared. If the app already has such changes when the user sends a request or accepts a permission prompt, a dialog warns first, because to undo the assistant's changes later also undoes the user's own. The user continues, or cancels and shares the changes first.

```mermaid
flowchart TD
  A["Write a request"] --> B{"Allow app changes?"}
  B -- "No: chat mode" --> C["Get an answer"]
  B -- "Yes: workflow mode" --> D["Get changes in the app"]
  C -. "a change is necessary" .-> E["Answer a permission prompt"]
  E -- "Yes" --> D
```

_The two modes, and the permission prompt that connects them._

While the assistant works, the user sees an activity trail. Each line is a short Norwegian status, for example "Leser App/ui/form/layouts/Side1.json" or "Validerer endringer". The model text also appears in the chat. The user can stop the run at any time.

At the end, the user gets a final message. It lists the changed files and the sources that the assistant used. Designer writes the changes into the app, where the user sees them as changes that are not shared. The user decides whether to share them. If the user changed one of the files while the assistant worked, Designer writes nothing and names the files. The user can give a thumbs up or a thumbs down on each answer.

```mermaid
sequenceDiagram
  actor U as User
  participant S as Assistant page
  participant A as Assistant
  U->>S: Write a request and send it
  S->>A: Start the run
  A-->>S: Status lines, for example Leser fil
  A-->>S: Model text
  A-->>S: Final message with files and sources
  opt The assistant saved changes
    S-->>U: The app has the changes, not shared yet
  end
  U->>S: Thumbs up or thumbs down
```

_One run, as the user sees it._

Some requests do not give changes:

- A message that does not seem to be about the app or Altinn Studio gets a decline that asks what the user means.
- An unsafe request gets a rejection.
- If the assistant cannot tell what to change, its answer says what it needs.
- If an uploaded document contains instructions to the assistant, the user gets a warning. The assistant does not obey these instructions.

## A second user: the assistant developer

The developers of the assistant use a different interface: the benchmark in a terminal. They run it after they change a prompt, a tool, a model or the loop code. One command runs the evals, compares the result with the baseline and writes a report page, `src/AI/assistant/benchmarks/reports/benchmark.html`.

The usual command is `python -m benchmarks.runner check --include-e2e --label "what changed"`. Without `--include-e2e`, the slow end-to-end builds do not run, and the run does not compare with the baseline.

```mermaid
flowchart LR
  A["Change a prompt, tool, model or code"] --> B["runner check"]
  B --> C["Read benchmark.html"]
  C --> D{"No regressions?"}
  D -- No --> A
  D -- Yes --> E["Make the run the baseline, commit BASELINE.json"]
```

_The developer loop. The new baseline goes into the same pull request as the change._
