# The benchmark

The benchmark answers one question: "I changed something. What did the change do?" Any change counts: a prompt, a
tool schema, a skill, a loop condition, a refactor or a model.

```bash
source .venv/bin/activate
python -m benchmarks.runner                 # the commands, what each does and when to run it
python -m benchmarks.runner check           # run the evals, compare with the baseline, write the report
python -m benchmarks.runner check --include-e2e   # also build apps, which takes many minutes
python -m benchmarks.runner behaviors       # what the assistant must do, and which eval tests each behavior
```

`check` runs each eval as a Langfuse experiment, compares the run with the baseline and the previous run, and writes
`benchmarks/reports/benchmark.html`. The baseline includes the end-to-end evals, so only a run with `--include-e2e`
compares with it. [README.md](README.md) describes the end-to-end evals, and [datasets/README.md](datasets/README.md)
the items.

## Words

The benchmark, its output and these docs use each of these words with one meaning only.

| Word         | Meaning                                                                                                |
| ------------ | ------------------------------------------------------------------------------------------------------ |
| behavior     | One thing that the assistant must do. [manifest.py](manifest.py) declares the behaviors.               |
| eval         | A dataset and the code that gives a score to each output.                                              |
| tested       | A behavior that an eval gives a score to. A behavior that no eval tests is a **gap**.                  |
| run          | One `runner check`. Its **run id** names it, such as `20261216T133731Z-my-change-b48a`.                |
| baseline     | The run that `BASELINE.json` names. `check` compares each new run with it.                             |
| axis         | One thing that can change the scores, such as the system prompt or the judge. A run records each axis. |
| test data    | The datasets, and the files that the items send to the model.                                          |
| scoring code | The evaluators, and the other code that gives the scores.                                              |
| hash         | A short hex value of a text, such as the system prompt. Two runs with the same hash had the same text. |
| noise        | A score change that the model causes, not the code.                                                    |

## The manifest

[manifest.py](manifest.py) declares the parts of the assistant as components, and what each part must do as behaviors.
An eval and an evaluator test a behavior. The report shows each gap on purpose, because a gap is the only way to see a
part of the assistant that nothing tests. Each behavior also states what its eval cannot see, and a task to fix it.
The report turns these into a prompt for a coding agent, with the evidence from the run.

Each skill of the assistant is a component, with one behavior for each app template. So the report shows the v8 and
the v9 score of a skill side by side, and a v9 regression cannot hide behind a v8 pass.

Two rules keep the manifest useful:

- **Evaluators are generic, and items are specific.** An evaluator for one property of one component catches only the
  defect that someone already found. A test fails when an evaluator name names a component or a property. The item
  holds the specifics, such as which field must show on which answer.
- **People declare the judgment, and the run calculates the evidence.** A person writes what a behavior checks and
  what it cannot see, and a reviewer reads it in a pull request. The numbers in a prompt come from the run, so they
  cannot go stale.

## A run records its axes

A run records the value of each axis, such as the commit, the models, the environment, the test data, and a hash of
the system prompt and of the tool schemas. [provenance.py](provenance.py) declares them. Some axes block a comparison.
When one of them is different and you did not name it with `--changed`, `check` shows no score changes. Without that
rule, nobody could say which change caused a score change.

```bash
python -m benchmarks.runner check --include-e2e --label "new loop prompt" --changed prompts
```

The evals run the models that the service reads from its configuration. To measure another model, set its variable
for the run, such as `LLM_MODEL_PLANNER`, as a deployment would. The run records it on the models axis.

## Scores are not the whole answer

A score shows only a part of an output. Two runs can get the same score and build different apps. So `check` reports
two things:

- a score that changed by more than the noise floor, 0.02
- an output that changed while the score and the model stayed the same, which a refactor must not do

The model does not give the same output twice, and one item is a large share of a small dataset. On a small dataset,
read a score change as noise until it is large, and read the comments on the scores before you look further.

## The runs and the baseline

The runs are in Langfuse. Each dataset run of one `check` has the same run id in its metadata, with all the axes.
A computer that never ran the benchmark can get a run and compare with it. `benchmarks/runs/` is only a local copy.

`BASELINE.json` in git names the baseline. To make a run the baseline is a decision, and a decision belongs in a
reviewed commit. The file also records the axes of the run, so a reviewer sees a manual edit.

```bash
python -m benchmarks.runner baseline --list
python -m benchmarks.runner baseline <run id> --why "made with the model change, #1234"
```

`check` ends with one result:

| Result         | What to do                                                                                     |
| -------------- | ---------------------------------------------------------------------------------------------- |
| CANNOT COMPARE | An axis is different, and you did not name it. Do the steps that the result shows.             |
| INCOMPLETE RUN | Tested behaviors got no score. Run the full check with `--include-e2e`, not with `--only`.     |
| NOT READY      | A score is worse, fails or is missing. Use the prompt in the report, then run the check again. |
| NO REGRESSIONS | Read the blind spots and the gaps. If you merge the change, make the run the baseline.         |
| NO BASELINE    | If the run shows what main does, make it the baseline.                                         |

A result without regressions supports a change, but it does not prove that the change is correct. A behavior can get
1.000 while its eval cannot see the part that you changed, and a gap has no score. Read both before you make a run the
baseline. Put the new `BASELINE.json` in the same pull request as the change. Nothing changes the baseline
automatically, because a baseline that changes by itself accepts a slow decline.

## What CI does

CI does not run the benchmark. A score is too noisy for CI to stop a pull request, the result needs a person to read
it, and a run costs money and needs secrets. Instead, the job **Benchmark baseline is up to date** in
[assistant-evals.yaml](../../../../.github/workflows/assistant-evals.yaml) makes sure that a pull request has a new
`BASELINE.json` when it needs one. The job does not block a merge.

A pull request needs a new baseline when it changes the test data, the scoring code, a prompt in `agents/prompts`, or
the system prompt or tool schemas of the assistant. Then old and new scores do not compare.

[impact.py](impact.py) declares which files are test data, scoring code or prompts. For the system prompt and the
tools, the job calculates their hashes and compares them with `BASELINE.json`. So it finds a change in any file, and it
cannot disagree with `check`. The job fails also when a change on main, not your change, made a hash different. Then
the baseline is already out of date, and your pull request records the new one.

A change to other code of the assistant, or to the body or the reference files of a skill, needs no new baseline,
because the old baseline is still a correct comparison. So you can change a skill in the same pull request as the code
that it describes. A new, removed or renamed skill, or a new description, needs a new baseline, because the system
prompt lists the skills with their descriptions.
If you think that a change can make the assistant worse, run `check --include-e2e` before you merge it. A change to
only the comments, the format or the docstrings of the scoring code needs no new baseline.

When the job fails, its log shows what to do. To get the result before you push, run the same check on your computer:

```bash
python -m benchmarks.runner impact
```

## What the benchmark does not do

- **Start a run from a browser.** The configuration is in reviewed files, so everyone knows what a number ran with.
- **Replace Langfuse.** Traces and scores still go there. The repository decides what the evals are, and Langfuse
  holds a copy.
- **Prove that a score is stable.** The checks always give the same result, and the model does not. The runs on disk
  are the data to calculate a band for each behavior on unchanged code.
