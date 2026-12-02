# Core loop and model adapters

Code: `src/AI/assistant/agents/core/loop.py`, `src/AI/assistant/agents/core/compaction.py`, `src/AI/assistant/agents/core/messages.py`, `src/AI/assistant/agents/core/llm_adapter.py`, `src/AI/assistant/agents/services/llm/llm_client.py`, `src/AI/assistant/shared/utils/pii_tokens.py`, `src/AI/assistant/shared/config/base_config.py`

## The loop

`run_loop` is the only place that decides what happens next. Each turn sends the messages to the model. If the response has no tool calls and the model did not stop at the token limit, the loop stops with `COMPLETED`. If it has tool calls, the loop runs the tools and adds the results as a new user message.

```mermaid
flowchart TD
  A["Compact the history if it is too large"] --> B["Call the model"]
  B --> C{"Tool calls in the response?"}
  C -- No --> D["COMPLETED"]
  C -- Yes --> E["Run the tools, add the results"]
  E --> A
```

_One turn of the loop._

The loop has five end states:

| Reason      | When                                                                                          |
| ----------- | --------------------------------------------------------------------------------------------- |
| `COMPLETED` | The model sends text with no tool calls.                                                      |
| `MAX_TURNS` | The loop used all its turns (`AGENTIC_LOOP_MAX_TURNS`).                                       |
| `STUCK`     | The model sent the same tool call with the same input 3 times in 5 turns.                     |
| `CANCELLED` | The user cancelled. The loop checks this at the start of each turn and after each model call. |
| `ERROR`     | The model call failed, or the output was cut at the token limit 3 times in a row.             |

Tool errors do not stop the loop. A bad argument, a refusal or an exception becomes an error result. The model reads it and tries again.

```mermaid
flowchart TD
  T["tool_use blocks from one turn"] --> S["Safe calls: parallel, max 10"]
  T --> U["Unsafe call: runs alone as a barrier"]
  S --> R["Results in the original order"]
  U --> R
```

_Tool dispatch. Reads run in parallel. Writes run one at a time._

```mermaid
sequenceDiagram
  participant L as Loop
  participant R as ToolRegistry
  participant T as Tool
  participant P as PermissionBroker
  L->>R: prepare_call(name, input)
  R-->>L: Validated args or an error
  L->>T: check_permission(args, ctx)
  opt denied and escalatable
    L->>P: request(session_id, action)
    P-->>L: granted or declined
  end
  L->>T: run(args, ctx)
  T-->>L: ToolResult, max 24000 chars
```

_One tool call. Each call also gets a Langfuse span._

Compaction does not change the stored history. It makes a smaller copy for the next model call. It keeps the first message (the goal) and the last 6 messages, and replaces the middle with a short digest.

## Model adapters

The service uses three model roles. The **actor** runs the loop. The **planner** runs intake and spec. The **default** role writes the goal suggestions. The request gate uses a decision model, `DECISION_MODEL`, which is not a language model. The model name decides the provider. A Claude model goes to Azure AI Foundry. Other models go to Azure OpenAI.

```mermaid
flowchart LR
  R["Role: actor, planner or default"] --> M["Model name from config"]
  M --> Q{"Claude model?"}
  Q -- Yes --> A["AnthropicAdapter, Azure AI Foundry"]
  Q -- No --> O["OpenAIAdapter, Azure OpenAI"]
```

_Provider selection. The loop uses `build_adapter`. The other steps use `LLMClient`._

The default model of each role is in `src/AI/assistant/shared/config/base_config.py`. Environment variables can change each one. `GET /health` shows the model of each role. The messages inside the loop use the Anthropic shape (text, tool_use and tool_result blocks). The OpenAI adapter translates them. Only the Anthropic adapter streams. With a Claude actor, the user sees text and tool placeholders before the turn ends. The OpenAI adapter does not stream, so the text of each turn comes when the turn ends.

Before each model call, the adapters, `LLMClient.call_sync` and the decisions client replace each personal identifier with a token, for example «EMAIL_1». This includes the request, the earlier turns, text attachments, the form spec and tool results. PDFs and images go to the model as they are. After the call, the tokens in the answer and in the tool calls become the values again, so a tool writes the real value and the user reads it. Each session has one store in `pii_tokens.py`, so a value has the same token in all calls of the session. The store also masks a value that it has where the detector in `pii.py` does not find it.
