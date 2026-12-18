# Prompt and skills

Code: `src/AI/assistant/agents/core/context.py`, `src/AI/assistant/agents/core/skills.py`, `agents/_skills/studio-*/`, `src/AI/assistant/agents/prompts/`, `src/AI/assistant/scripts/sync_prompts.py`

## The loop system prompt

The system prompt of the loop is built in code, from fixed sections and session facts. It explains the four parts of an Altinn app: layouts, data models, text resources and policy. It also lists rules that models often break.

```mermaid
flowchart LR
  S["Fixed sections: identity, rules, tool use"] --> P["System prompt"]
  V["App version profile, v8 or v9"] --> P
  K["Skill listing"] --> P
  X["Session facts, form spec, final answer rules"] --> P
```

_The parts of the loop system prompt. The final answer rules are different for chat mode and workflow mode._

## Skills

The assistant loads the skills that `ASSISTANT_SKILLS` in `src/AI/assistant/agents/core/skills.py` lists, from `agents/_skills/`. The other skills there are only for coding agents.

Skills use progressive disclosure. The prompt has only the name and the description of each skill. The model calls the `skill` tool to get the body, or a file that the body links to. A long body comes in parts, as [Tools](tools.md) describes.

```mermaid
sequenceDiagram
  participant M as Model
  participant T as skill tool
  participant F as Skill files
  M->>T: skill(skill=studio-text-resources)
  T->>F: Read SKILL.md
  F-->>T: Body text
  T-->>M: Body as tool result, plus a source
  M->>T: skill(skill=studio-text-resources, file=references/v8.md)
  T-->>M: Text for v8 apps
```

_A skill load. The trace lists the skill as a source for the evaluators. The chat does not show it, because the user cannot open it._

To add a skill, make `agents/_skills/studio-<topic>/SKILL.md` in the [Agent Skills](https://agentskills.io/specification) format, and add its name to `ASSISTANT_SKILLS`, and to `shippedSkillDirs` in `src/cli/cmd/dev/main.go` for studioctl to ship it. The loader reads these fields:

- `name`, which is the same as the folder name.
- `description`, which is necessary. The listing cuts it at 250 characters.

Keep each `SKILL.md` under 500 lines and 5,000 tokens, as the specification recommends. Put the files that the body links to in `references/`. `references/v8.md` or `references/v9.md` holds text for apps of that version. The model loads these files with the `file` argument of the `skill` tool, because `read_file` reads only the app repository.

Write a skill for each agent that loads it: the assistant, and coding agents in a local clone of the app, which get the skills from studioctl. The assistant cannot build or run an app, so a skill must not tell the reader to do this. A skill must not name the assistant's tools, because other agents do not have them. Each item under "Before you finish" must be one that the reader can check in the files of the app. If the build checks a rule, state the rule, but do not give its `ALTINNAPP` code. The build message gives the code and the fix, and the rules change with each release of the app libraries. Coding agents get the build and run steps from the `studioctl` skill in `agents/_skills/studioctl/`.

The workflow `skill-links.yaml` checks the web links in every skill in `agents/_skills/`. The unit tests check that each relative link stays in its skill.

## Prompts for spec

```mermaid
flowchart TD
  C["get_prompt_with_langfuse"] --> Q{"Langfuse on and prompt found?"}
  Q -- Yes --> L["Langfuse version, label production"]
  Q -- No --> F["Local .md file in agents/prompts"]
```

_Prompt loading. The CI workflow `assistant-prompts.yaml` publishes a changed prompt after the merge to main._

For names, publication, drift and retired prompts, refer to [agents/prompts/README.md](../../agents/prompts/README.md).
