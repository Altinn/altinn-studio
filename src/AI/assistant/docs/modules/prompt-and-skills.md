# Prompt and skills

Code: `src/AI/assistant/agents/core/context.py`, `src/AI/assistant/agents/core/skills.py`, `src/AI/assistant/agents/skills/`, `src/AI/assistant/agents/prompts/`, `src/AI/assistant/scripts/sync_prompts.py`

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

The assistant loads every skill in `src/AI/assistant/agents/skills/`. They are the assistant's own, not the skills for coding agents in `agents/_skills/`.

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
```

_A skill load. The trace lists the skill as a source for the evaluators. The chat does not show it, because the user cannot open it._

### What a skill holds

**Write each fact in the docs. Write it in a skill also, only if an agent has the link to the docs and makes an error.**

The agent is the assistant, or a coding agent such as Claude Code on the computer of an app developer. Both have general knowledge, the files of the app, the schemas and the docs. If one of these is sufficient, leave the fact out of the skill, and link the docs page. If the docs lack a fact or have it wrong, the skill holds the fact until the docs are correct. A coding agent does not have the assistant's prompt and tools, so a fact that is only there also goes in the skill.

Add a line when a model that we support makes an error without it. The models are the model of the assistant and, for coding agents, Claude Sonnet. Remove a line only when the weakest model succeeds without it, because a stronger model can succeed where the weakest one fails. Today, the weakest is the model of the assistant. A line that no test touches stays.

To test a line, remove it, keep the docs link, and let the agent do a task that needs the line. In the pull request, name the task, the model and what went wrong. Where the benchmark has no task, compare the skill with the docs page. If the page lacks a fact and the app fails without it, add the fact to the page.

### Write a skill

To add a skill, make `src/AI/assistant/agents/skills/studio-<topic>/SKILL.md` in the [Agent Skills](https://agentskills.io/specification) format. The loader reads these fields:

- `name`, which is the same as the folder name.
- `description`, which is necessary. The listing cuts it at 250 characters.

Keep each `SKILL.md` near 1,000 tokens. Put the text for v8 and v9 in the same file, and mark what is different. If a skill needs a file of its own, put it in `references/`. The model loads it with the `file` argument of the `skill` tool, because `read_file` reads only the app repository.

Write a skill for each agent that loads it: the assistant, and coding agents in a local clone of the app when studioctl ships the skills. The assistant cannot build or run an app, so a skill must not tell the reader to do this. A skill must not name the assistant's tools, because other agents do not have them. If the build checks a rule, state the rule, but do not give its `ALTINNAPP` code. The build message gives the code and the fix, and the rules change with each release of the app libraries. Coding agents get the build and run steps from the `agents/_skills/app-development/` skill.

The workflow `assistant-skill-links.yaml` checks the web links in the skills. The unit tests check that each relative link stays in its skill.

## Prompts for spec

```mermaid
flowchart TD
  C["get_prompt_with_langfuse"] --> Q{"Langfuse on and prompt found?"}
  Q -- Yes --> L["Langfuse version, label production"]
  Q -- No --> F["Local .md file in agents/prompts"]
```

_Prompt loading. The CI workflow `assistant-prompts.yaml` publishes a changed prompt after the merge to main._

For names, publication, drift and retired prompts, refer to [agents/prompts/README.md](../../agents/prompts/README.md).
