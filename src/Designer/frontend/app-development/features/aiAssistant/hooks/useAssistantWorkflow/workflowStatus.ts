import type {
  AssistantMessageData,
  PermissionRequest,
  TrailStep,
  WorkflowStatus,
} from '@designer/assistant';
import { getAssistantMessageTimestamp } from '../../utils/messageUtils';

const INITIAL_WORKFLOW_MESSAGE = 'Tenker på oppgaven';

export type WorkflowStatusByThread = Record<string, WorkflowStatus>;

export type WorkflowStatusUpdate = (
  status: WorkflowStatus | undefined,
) => WorkflowStatus | undefined;

export type SetWorkflowStatus = (
  threadId: string,
  status: WorkflowStatus | WorkflowStatusUpdate,
) => void;

export type StatusMessage = {
  text: string;
  toolUseId?: string;
  runStartedAtMs: number;
  receivedAtMs: number;
};

export function updateThreadStatus(
  statusByThread: WorkflowStatusByThread,
  threadId: string,
  status: WorkflowStatus | WorkflowStatusUpdate,
): WorkflowStatusByThread {
  const currentStatus = statusByThread[threadId];
  const nextStatus = typeof status === 'function' ? status(currentStatus) : status;
  if (nextStatus === undefined || nextStatus === currentStatus) return statusByThread;
  return { ...statusByThread, [threadId]: nextStatus };
}

export function createStartedStatus(threadId: string): WorkflowStatus {
  const initialStep: TrailStep = {
    id: 'initial',
    message: INITIAL_WORKFLOW_MESSAGE,
    offsetMs: 0,
  };
  return {
    isActive: true,
    sessionId: threadId,
    currentStep: 'Initializing',
    message: INITIAL_WORKFLOW_MESSAGE,
    steps: [initialStep],
  };
}

export function createCompletedStatus(
  threadId: string,
  assistantMessage: AssistantMessageData,
): WorkflowStatus {
  return {
    isActive: false,
    sessionId: threadId,
    currentStep: 'Completed',
    message: 'AI agent workflow completed successfully',
    lastCompletedAt: getAssistantMessageTimestamp(assistantMessage),
    filesChanged: assistantMessage.filesChanged || [],
  };
}

export function createStillRunningStatus(
  threadId: string,
  previousStatus: WorkflowStatus | undefined,
): WorkflowStatus {
  return {
    ...previousStatus,
    isActive: true,
    sessionId: previousStatus?.sessionId ?? threadId,
  };
}

export function withStatusMessage(
  status: WorkflowStatus,
  { text, toolUseId, runStartedAtMs, receivedAtMs }: StatusMessage,
): WorkflowStatus {
  const steps = status.steps ?? [];
  const lastStep = steps.at(-1);

  const matchIndex = toolUseId ? findStepIndexByToolUseId(steps, toolUseId) : -1;
  if (matchIndex >= 0) {
    const updated: TrailStep = { ...steps[matchIndex], message: text };
    return {
      ...status,
      message: text,
      steps: [...steps.slice(0, matchIndex), updated, ...steps.slice(matchIndex + 1)],
    };
  }

  // Dedupe identical text bursts; refresh legacy `message` only.
  if (lastStep?.message === text) {
    return { ...status, message: text };
  }

  const newStep: TrailStep = {
    id: `${steps.length}-${Math.round(receivedAtMs)}`,
    message: text,
    offsetMs: receivedAtMs - runStartedAtMs,
    toolUseId,
  };
  return { ...status, message: text, steps: [...steps, newStep] };
}

export function withPermissionRequest(
  status: WorkflowStatus | undefined,
  permissionRequest: PermissionRequest,
): WorkflowStatus | undefined {
  if (!status?.isActive) return status;
  return { ...status, permissionRequest };
}

export function withoutPermissionRequest(
  status: WorkflowStatus | undefined,
): WorkflowStatus | undefined {
  if (!status?.permissionRequest) return status;
  const { permissionRequest: _cleared, ...rest } = status;
  return rest;
}

export function findThreadIdByPermissionRequestId(
  workflowStatusByThread: WorkflowStatusByThread,
  requestId: string,
): string | undefined {
  return Object.keys(workflowStatusByThread).find(
    (threadId) => workflowStatusByThread[threadId].permissionRequest?.requestId === requestId,
  );
}

function findStepIndexByToolUseId(steps: TrailStep[], toolUseId: string): number {
  for (let index = steps.length - 1; index >= 0; index--) {
    if (steps[index].toolUseId === toolUseId) return index;
  }
  return -1;
}
