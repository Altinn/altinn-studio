export interface AssistantMessageData {
  content?: string;
  /** The session branch that the assistant pushed a commit to. Designer checks out only this branch. */
  pushedBranch?: string;
  traceId?: string;
  eventId?: string;
}

export interface WorkflowStatusData {
  message?: string;
  status?: string;
  done?: boolean;
  /** Milliseconds since the run started, stamped by the assistant service.
   *  Lets a tab that adopts an in-flight run anchor its trail timers at the
   *  actual run start instead of at the first event it happens to receive. */
  elapsed_ms?: number;
  /** Stable id of the model's tool_use block. Lets the frontend match
   *  a follow-up call message to its pending placeholder and collapse
   *  them into a single journal entry. */
  tool_use_id?: string;
}

export interface WorkflowEventBase {
  session_id?: string;
}

export interface AssistantMessageEvent extends WorkflowEventBase {
  type: 'assistant_message';
  data: AssistantMessageData;
}

export interface WorkflowStatusEvent extends WorkflowEventBase {
  type: 'workflow_status' | 'status';
  data: WorkflowStatusData;
}

export interface AssistantMessageChunkData {
  text: string;
  turn?: number;
}

export interface AssistantMessageChunkEvent extends WorkflowEventBase {
  type: 'assistant_message_chunk';
  data: AssistantMessageChunkData;
}

export interface DoneEvent extends WorkflowEventBase {
  type: 'done';
  data: { success?: boolean; message?: string };
}

export interface ErrorEvent extends WorkflowEventBase {
  type: 'error';
  data: {
    done?: boolean;
    success?: boolean;
    status?: string;
    message?: string;
  };
}

/** The agent asks the user to allow changes in a read-only session. */
export interface PermissionRequestEvent extends WorkflowEventBase {
  type: 'permission_request';
  data: {
    request_id: string;
    message?: string;
    /** Set when the prompt was answered (in any tab) or timed out — every
     *  tab showing the run must dismiss its prompt. */
    resolved?: boolean;
    granted?: boolean;
  };
}

export type WorkflowEvent =
  | AssistantMessageEvent
  | AssistantMessageChunkEvent
  | WorkflowStatusEvent
  | DoneEvent
  | ErrorEvent
  | PermissionRequestEvent;
