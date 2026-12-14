# Level 2: System context

_How is the service connected with other services?_

Designer code:

- `src/Designer/backend/src/Designer/Controllers/AssistantWorkflowController.cs`
- `src/Designer/backend/src/Designer/Hubs/Assistant/`
- `src/Designer/backend/src/Designer/Services/Implementation/Assistant/`
- `src/Designer/backend/src/Designer/Evaluators/CanUseAiAssistantEvaluator.cs`
- `src/Designer/frontend/app-development/features/aiAssistant/`
- `src/Designer/frontend/libs/designer-assistant/`

The browser never calls the assistant service. The Designer backend is between them. The browser sends its commands to `AssistantWorkflowController` and gets events through SignalR (`AssistantProxyHub`). Designer sends commands to the assistant service over HTTP and gets events through one WebSocket for each developer. When a run ends, the assistant service sends the change set to Designer over HTTP. In Kubernetes, the assistant service is the internal service `altinn-altinity-agents`. It listens on port 80 and sends traffic to the container on port 8071. A NetworkPolicy lets only the Designer pods connect to it.

```mermaid
flowchart LR
  B["Browser: Designer frontend"] -->|HTTP and SignalR| D["Designer backend"]
  D -->|HTTP and WebSocket: app files in, events out| A["Assistant service"]
  A -->|HTTP: change set, data model files, access packages and roles| D
  A -->|model calls| L["Azure AI models"]
```

_The main path. The assistant service has no access to Gitea. Azure OpenAI and Azure AI Foundry host the models._

```mermaid
flowchart LR
  A["Assistant service"] -->|traces, prompts, scores| F["Langfuse"]
  A -->|web_fetch| W["docs.altinn.studio"]
  Q["Designer scheduler"] -->|nightly trace cleanup| A
```

_Support services. Langfuse is optional. Without it, the service records no traces and uses local prompt files._

## Connect

The browser connects to `AssistantProxyHub`, and Designer adds the connection to the SignalR group of the developer. The replica that gets a command from the browser opens a WebSocket to the assistant service for the developer, if it has none. It sends a session frame and waits for the confirmation before it sends the command. The assistant service sends the events of a developer only on the last socket that got a session frame. It closes the previous socket, and the new socket continues from the first event that the previous socket did not send. Thus each tab gets each event one time. The socket stays open when the user reloads the page, so a run continues to send events after a reload.

```mermaid
sequenceDiagram
  participant B as Browser
  participant D as Designer backend
  participant A as Assistant service
  B->>D: Connect to AssistantProxyHub
  B->>D: A command, such as a start
  D->>A: Open WebSocket /ws, if the replica has none for the developer
  D->>A: Frame type=session with session_id and developer
  A->>A: Close the developer's previous WebSocket
  A-->>D: Frame type=session, status=registered
```

_Connection setup. The assistant service sends events by developer, not by tab._

## Start a run

Designer sends the files of the developer's working copy in the start request, also the changes that are not committed. It leaves out `.git` and the files that git ignores, and refuses an app with more than 20 MB of files. Designer also makes an API key for each run, which expires after 20 minutes. The assistant service uses the key only to let the Designer API generate data model files.

Designer also selects the organization that the model usage of the run is recorded on, and sends it as `cost_org`. In a repository of an organization, it is that organization. In the developer's own repository, it is the one organization with access to the assistant that the developer is a member of. If the developer is a member of more than one, it is `unattributed`.

The browser sends the message and its attachments in one multipart request. Designer accepts PDF, Markdown, text and image files up to 20 MB each. The load balancer limits the full request to 50 MB, so the browser accepts up to 45 MB of attachments for a message. Designer sends the files as base64 in the start request. Designer keeps no data between requests, so any replica can handle a request.

```mermaid
sequenceDiagram
  participant B as Browser
  participant D as Designer backend
  participant A as Assistant service
  B->>D: POST .../assistant/threads/ID/workflow with the message and files
  D->>D: Check feature access and thread owner
  D->>D: Make an API key that expires after 20 min, and read the working copy
  D->>A: POST /api/agent/start with the app files, X-Api-Key and X-Developer
  A->>A: Commit the app files as the baseline
  A-->>D: accepted, mode is chat or workflow
  D-->>B: 204 No Content
  Note over A: The run continues as a background task
```

_The start request returns quickly. The real work happens after the response._

## Events come back

The assistant service pushes events on the WebSocket. Designer sends each event to the SignalR group of the developer, and the Redis backplane delivers it to tabs on other replicas. Designer also saves the final answer in its own database, so the answer is not lost when no tab is open. If the events move to the socket of another replica when an answer comes, both replicas can save the answer. The database keeps one message for each event id, so the thread shows the answer one time. The browser does not save the answer. It gets the saved answer from Designer.

```mermaid
sequenceDiagram
  participant A as Assistant service
  participant D as Designer backend
  participant DB as Designer database
  participant B as Browser tabs
  A-->>D: status and assistant_message_chunk frames
  D-->>B: ReceiveAgentMessage to the developer group
  A->>D: POST the change set, see the next section
  A-->>D: assistant_message with the changed files
  D->>DB: Save the message in the chat thread
  D-->>B: assistant_message with persistedMessageId and the changed files
  A-->>D: done
```

_Event flow from the assistant service to the user._

## Changes come back

When a run ends, the assistant service sends the change set to `POST /designer/api/{org}/{app}/assistant/threads/{threadId}/changes` before it sends the final answer. It calls with the API key that Designer made for the run. Designer checks that the developer of the key owns the thread in that app. The other endpoints of `AssistantWorkflowController` refuse API keys, so the key cannot start or steer a run.

Designer writes the change set into the working copy. If the working copy is on another branch, or a file no longer has the content that the assistant started from, Designer writes nothing and answers with the reason: the files that changed, or that the branch changed. If a write fails, Designer puts back the files it wrote. When Designer has written the change set, it tells each open tab of the developer to get the data of its app again, through the hub that also tells the tabs about deployments. The assistant service puts the files that Designer wrote, or a sentence that gives the reason, in the final answer.

The change set does not go on the WebSocket, because the assistant service sends each event there at most once. A Designer deploy during a run would lose the changes, and the runner deletes the working copy of the turn when the turn ends. The HTTP call gets an answer, so the assistant service sends the change set again for up to five minutes when it cannot reach Designer or Designer fails. Designer finds a change set that it already wrote and gives the same answer, so a second call changes nothing.

```mermaid
sequenceDiagram
  participant A as Assistant service
  participant D as Designer backend
  participant B as Browser tabs
  A->>D: POST the change set with the API key of the run
  D->>D: Check the thread, write the change set into the working copy
  D-->>B: EntityUpdated: get the app data again
  D-->>A: The files that Designer wrote, or why it wrote nothing
```

_The change set of a run. The assistant service sends it again if it gets no answer._

The next commit in Studio names the assistant as co-author: Designer marks the working copy with the file `.git/studio-assistant-changes`, and adds a `Co-authored-by: Studio Assistant` trailer to the next commit message.

## Permission prompt and cancel

In chat mode, the first write tool call stops the loop and sends a `permission_request` event. The loop waits for the answer for a maximum of 300 seconds. No answer counts as "no". A cancel request sets a flag. The loop reads the flag at the start of each turn. The assistant service cannot cancel a run that has not started, so the browser sends a cancel only after the start request has answered.

```mermaid
sequenceDiagram
  participant B as Browser
  participant D as Designer backend
  participant A as Assistant service
  A-->>B: permission_request with request_id, through Designer
  B->>D: POST .../workflow/permission with requestId and granted
  D->>A: POST /api/agent/permission/ID
  A-->>B: permission_request with resolved=true
  B->>D: POST .../workflow/cancel
  D->>A: POST /api/agent/cancel/ID
  A-->>B: error event with status=cancelled
```

_Two user actions during a run. Designer checks that the developer can use the assistant and owns the thread. The assistant service checks that the caller owns the session._

## Deploy

A merge to main that changes `src/AI/assistant` goes to staging and production. The workflow `deploy-studio-assistant.yaml` builds the image, publishes the manifests as an OCI artifact and tags the artifact for each environment. Flux then does the rollout.

The pod gets the Azure key and the Langfuse settings from Key Vault. The model names are not in the manifest, so they come from the defaults in code.

```mermaid
flowchart LR
  M["Merge to main"] --> A["GitHub Actions: image and OCI artifact"]
  A --> F["Flux: staging, prod"]
  F --> P["Assistant service pod"]
  K["Key Vault, through External Secrets"] --> P
```

_The deploy path. A change to the code goes to production in a few minutes._

## The benchmark

The benchmark runner is a local command line tool. It does not run in production. Most evals call the models directly with the production prompts, without the assistant service. Only the end to end eval starts real runs on a local assistant service, through the same `/api/agent/start` route that Designer uses.

```mermaid
flowchart LR
  R["Benchmark runner, local"] -->|datasets, experiments, scores| F["Langfuse"]
  R -->|fast evals: direct model calls| M["Azure AI models"]
  R -->|end to end: start and poll runs| A["Assistant service"]
  R -->|make and clone the bench app| G["Gitea"]
```

_What the runner connects to. Langfuse holds the dataset items and the results of each run._

An end to end item makes two traces in Langfuse. The runner trace has the scores. The agent trace has the model calls. The runner sends an `experiment` object in the start request, and the agent puts it on its trace. This connects the two traces.

```mermaid
sequenceDiagram
  participant R as Runner
  participant F as Langfuse
  participant A as Assistant service
  participant G as Gitea
  R->>F: run_experiment, get the dataset items
  loop each item, one at a time
    R->>G: Clone the bench app
    R->>A: POST /api/agent/start with the app files and experiment context
    R->>A: GET /api/agent/status until the run ends
    R->>R: Apply the change set from the status, and score the app against the rubric
    R->>F: Item scores on the task trace
  end
```

_One end to end eval. A run with an `experiment` object has no thread in Designer, so the agent keeps the change set in the session status. The runner applies it to its own copy of the app, as Designer does._

GitHub Actions does not run the benchmark. The workflow `assistant-evals.yaml` only checks if a pull request makes the current baseline invalid. Scores change between runs, and a run costs money and needs secrets. For these reasons, the bench is a local command. [Benchmarks](modules/benchmarks.md) describes the CI gate.
