# Benchmarks

Code: `src/AI/assistant/benchmarks/`, `.github/workflows/assistant-evals.yaml`

The benchmark answers one question: "I changed something. What did the change do?" Its parts are the manifest, the evals, the check command, the run history with the baseline, the datasets and the CI check.

For how to run it and the words it uses, refer to [benchmarks/EVALS.md](../../benchmarks/EVALS.md). For the end-to-end evals and their prerequisites, refer to [benchmarks/README.md](../../benchmarks/README.md).

## Manifest and registry

Code: `src/AI/assistant/benchmarks/manifest.py`, `src/AI/assistant/benchmarks/registry.py`

`manifest.py` declares what the agent must do, as components and behaviors. A behavior is **tested** when a dataset and an evaluator give it a score. A behavior that no eval tests is a **gap**, and the report shows it. Each skill of the assistant is a component with one behavior for each app template, so the report shows the v8 and v9 scores of a skill together. `registry.py` lists each eval and its kind.

## Four kinds of eval

Code: `src/AI/assistant/benchmarks/decisions.py`, `src/AI/assistant/benchmarks/planner.py`, `src/AI/assistant/benchmarks/generation.py`, `src/AI/assistant/benchmarks/agent_task.py`

The kinds differ in how much of the agent they run. A decision eval sends a request to the request gate of production `RUNS` times, because the decision model does not always give the same probability. A planner eval sends a document from `benchmarks/assets` to spec extraction, one call to the planner model, and scores the form spec it returns. A generation eval replays one decision point: the conversation, the recorded system prompt and the tool list go to the model, but the tools do not run. Only the e2e eval runs tools and builds the app.

```mermaid
flowchart LR
  D["decision: the request gate, three runs"] --> L["planner: one planner call with a file"]
  L --> G["generation: one actor turn, tools do not run"]
  G --> E["e2e: full run, tools run, the app builds"]
```

_From the fastest kind to the most complete kind. An e2e item takes minutes. A decision item takes seconds._

There is one e2e eval for each app template in `src/App/template`. Each run makes a new app from the template, as Designer does (`bench_app.py`), and the assistant builds on it. `app_checks.py` then gives the app with the saved changes one score for each skill, from a rubric that finds fields by title, so two correct runs can use different IDs. The checks read the files and do not run the app. `build_check.py` builds the app in the build stage image of the app's Dockerfile for v8, or of Studio's default for v9, and the analyzers of the app library check its configuration in the build.

```mermaid
flowchart TD
  T["Copy the template, do Designer's steps, push"] --> A["The assistant builds on the files and answers with a change set"]
  A --> B["Apply the change set to a clone and load the app"]
  B --> C["Structural scores and one score for each skill"]
  C --> D["Build the app with dotnet build"]
```

_How `AgentTask` scores one built app. The files are the ground truth, not the trace._

## The check command

Code: `src/AI/assistant/benchmarks/runner.py`, `src/AI/assistant/benchmarks/check.py`, `src/AI/assistant/benchmarks/report.py`

`check` runs each selected eval as one Langfuse experiment. The e2e eval runs one item at a time. The other evals run up to 5 items at a time. After the scores, a judge model (`LLM_MODEL_EVAL_JUDGE`) reads the evidence and writes a short review. `--no-review` skips this step.

```mermaid
flowchart TD
  A["Select the evals of the tested behaviors"] --> B["Run each eval as a Langfuse experiment"]
  B --> C["Map the item scores onto behaviors"]
  C --> D["Record the axes"]
  D --> E["Compare and write benchmark.html"]
```

_The steps of `runner check`._

## Axes, baseline and results

Code: `src/AI/assistant/benchmarks/provenance.py`, `src/AI/assistant/benchmarks/runstore.py`, `src/AI/assistant/benchmarks/diff.py`, `src/AI/assistant/benchmarks/remote.py`

Each run records its axes. An axis is one thing that can change the scores of a run, for example the code commit, the models, the prompt versions and hashes of the system prompt and the tool schemas. Some axes block a comparison. If one of them is different and the developer did not name it with `--changed`, the comparison stops. `BLOCKING_AXES` in `src/AI/assistant/benchmarks/provenance.py` lists them.

The runs live in Langfuse. The folder `src/AI/assistant/benchmarks/runs/` is only a local cache. The choice of baseline lives in git, in `BASELINE.json`. The reason: to make a run the baseline is a decision, and a decision must be in a reviewed commit. A score change smaller than 0.02 is noise. The report also shows when an output changed but the score did not.

```mermaid
flowchart TD
  A{"Undeclared blocking axis differs?"} -- Yes --> R["CANNOT COMPARE"]
  A -- No --> B{"Regression, failure or no score?"}
  B -- Yes --> N["NOT READY"]
  B -- No --> O["NO REGRESSIONS"]
```

_The main results. Two more exist: INCOMPLETE RUN (a tested behavior got no score) and NO BASELINE._

## Datasets and harvest

Code: `src/AI/assistant/benchmarks/datasets/`, `src/AI/assistant/benchmarks/dataset_sync.py`, `src/AI/assistant/benchmarks/harvest.py`

The items are JSONL files in the repository, so a reviewer can read each case in a diff. Each item must have a note that tells why the case exists. `dataset_sync` copies the files to the Langfuse datasets. An experiment runs the Langfuse copy, and the runner warns when the two have a different number of items. `harvest.py` makes `loop_traces.jsonl` from production traces.

```mermaid
flowchart LR
  T["Production traces"] --> H["harvest.py"]
  H --> J["datasets/*.jsonl"]
  J --> S["dataset_sync.py"]
  S --> F["Langfuse datasets"]
```

_Where the items come from. `harvest.py` makes the loop items from real runs._

## CI check of the baseline

Code: `src/AI/assistant/benchmarks/impact.py`, `.github/workflows/assistant-evals.yaml`

`impact.py` finds out if a pull request needs a new baseline. It has path rules for the test data, the scoring code and the prompts, and it compares hashes of the system prompt and the tools with `BASELINE.json`. [What CI does](../../benchmarks/EVALS.md#what-ci-does) gives the rules and what to do when the job fails.

```mermaid
flowchart TD
  A["Changed files in the pull request"] --> B["Path rules in impact.py"]
  A --> C["Hashes of the system prompt and the tools"]
  B --> D{"New baseline needed and no new BASELINE.json?"}
  C --> D
```

_The check fails on "yes". It never runs the benchmark and needs no secrets._
