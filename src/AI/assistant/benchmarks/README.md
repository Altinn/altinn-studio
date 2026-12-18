# The end-to-end evals

This is the only eval that builds a real app. For each app template, `Benchmarks/app-v8` and `Benchmarks/app-v9`:

1. The runner makes a new app from the template in [src/App/template](../../../App/template) and pushes it to the
   local Gitea.
2. The runner sends the files of the app to the assistant, which builds the app that the item asks for.
3. The runner reads the change set from the session status, writes it into its own clone, as Designer does, and scores
   the files. The agent keeps the change set there because a bench run has no thread in Designer.

A run takes many minutes, so `check` runs it only with `--include-e2e`. [EVALS.md](EVALS.md) is the entry point to
the benchmark.

## When to run it

Run it before you merge a change to the prompts, the tools, the skills, the loop or the models. Run it after a model
or an SDK update. Describe the change with `--label`. One item builds one app per template, and the model does not
build the same app twice. So compare the scores over several runs, and read the comments.

## The app the assistant starts from

The runner makes a new app for each eval in a run, named `bench-<template>-<time>` in `BENCH_ORG`. It copies the
template from the working tree and does the steps that Designer does when it creates an app. Designer's create-app
endpoint does not accept an API key, so [bench_app.py](bench_app.py) repeats the steps of
`RepositoryService.CreateService`. Change the module when that method changes. The runner keeps the apps, so you can
open them in Studio after a run.

## The item and its scores

The item is in [datasets/app_build.jsonl](datasets/app_build.jsonl). Its goal asks for a full app from a PDF: three
languages, prefill, fields that show on an answer, code lists, validation, an attachment, a PDF task with a page of
its own, a gateway, signing, rights for each task and a custom receipt. Integrations, payment and C# code are not in
the goal.

The rubric in `expectedOutput` holds what the goal asks for: field titles, values and rights. A check finds a field
by its title, so two runs can use different IDs and paths. [app_checks.py](app_checks.py) gives one score for each
skill. A score is the share of its checks that pass, and its comment names each check that fails.
[app_model.py](app_model.py) knows where v8 and v9 keep each part, as the skills' version files say. The structural
scores in [evaluators.py](evaluators.py), such as the page count, come with the skill scores. A build that saves no
changes gets `bench_built` 0, with what the assistant said in its comment, and no other scores.

The checks read the files, and the [build check](#build-check) builds them. They do not run the app. A `hidden`
expression, a gateway condition and a validation rule must read the right fields and name the right answer or limit,
but one that compares the wrong way still passes.

To see the structural rubric of an app that you know is correct:

```bash
python -m benchmarks.runner rubric --from-app /path/to/a/clone
```

## Prerequisites

| What                                        | Check                                                                    |
| ------------------------------------------- | ------------------------------------------------------------------------ |
| The local Designer stack runs               | `curl -s -o /dev/null -w '%{http_code}' http://studio.localhost` → `200` |
| The assistant service runs                  | `curl -s http://localhost:8071/health` has `models`                      |
| `.env` in this folder has the Langfuse keys | see [.env.example](../.env.example)                                      |
| A Designer API key in `.env`                | `python -m benchmarks.bootstrap_api_key --write-env`                     |
| Docker runs, for the build check            | `docker info`                                                            |
| The score configs are in Langfuse           | `python -m benchmarks.runner ensure-configs`                             |

Without `models` in `/health`, the run stops, because it cannot connect the scores to a model. Build the assistant
service image again. Make the API key again after you delete the database volume. Run `ensure-configs` again after
someone adds a score.

`AGENT_DESIGNER_API_KEY` must be a Designer API key, not a Gitea token. The gitea-proxy checks the key with Designer.
The key's user must be able to create repositories in `BENCH_ORG`, which is `ttd` unless you set it.

```bash
python -m benchmarks.dataset_sync                               # after a change to the item
python -m benchmarks.runner check --include-e2e --label "what you changed"
python -m benchmarks.runner check --include-e2e --only Benchmarks/app-v9
```

## Build check

The runner builds the app with `dotnet build` in Release, the configuration of the deploy build, and gives it
`bench_app_builds`. The build runs in Docker, in the .NET SDK image of the build stage in the app's Dockerfile for v8, or
of Studio's default in [src/App/base-images](../../../App/base-images) for v9, because the deploy builds with that
image. An app that names an image that does not exist gets 0, and so does an app without a build stage. The
build does not run the rest of the Dockerfile, so `bench_scaffold_intact` checks that the Dockerfile is the template's. The app is mounted read-only, because MSBuild runs what the project file says, and the assistant can
change the project file. The volume `assistant-bench-nuget` keeps the NuGet packages between builds.

The analyzers of the app library run in the build. In v9 they report errors in `applicationmetadata.json`,
`process.bpmn`, the policy and the configuration of each task, so the score checks more than the C# code. The v8
library has almost no analyzers. The rules come with the library version of the template, so an update of the template
can move the score. The comment lists the errors.

When Docker, a registry or NuGet is not available, the runner writes a log line and sends no build score. A build that
takes more than 15 minutes gets 0, because the project file of the app can make the build hang.

No check loads the pages of the app. `build.pages-render` in the manifest is a gap until one does.

## Troubleshooting

- **The bench app is not created.** The error says what to check. Usually the API key's user is not in a team of
  `BENCH_ORG` that can create repositories.
- **A new score does not show in Langfuse.** Run `ensure-configs` again.
