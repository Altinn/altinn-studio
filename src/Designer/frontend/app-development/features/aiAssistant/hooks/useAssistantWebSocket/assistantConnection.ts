import { HubConnectionState } from '@microsoft/signalr';
import type { HubConnection } from '@microsoft/signalr';
import type { ConnectionStatus, WorkflowEvent } from '@designer/assistant';

export enum AssistantClientsName {
  ReceiveAgentMessage = 'ReceiveAgentMessage',
}

type AgentMessageSubscriber = (message: WorkflowEvent) => void;
type ConnectionStatusSubscriber = (status: ConnectionStatus) => void;

const agentMessageSubscribers = new Set<AgentMessageSubscriber>();
const dispatchedConnections = new WeakSet<HubConnection>();
const connectionStatusSubscribers = new Set<ConnectionStatusSubscriber>();
const statusTrackedConnections = new WeakSet<HubConnection>();

export function subscribeToAssistantConnection(
  connection: HubConnection,
  onAgentMessage: AgentMessageSubscriber,
  onConnectionStatus: ConnectionStatusSubscriber,
): () => void {
  ensureAgentMessageDispatcher(connection);
  ensureConnectionStatusTracker(connection);
  agentMessageSubscribers.add(onAgentMessage);
  connectionStatusSubscribers.add(onConnectionStatus);
  return () => {
    agentMessageSubscribers.delete(onAgentMessage);
    connectionStatusSubscribers.delete(onConnectionStatus);
  };
}

export function readConnectionStatus(connection: HubConnection): ConnectionStatus {
  switch (connection.state) {
    case HubConnectionState.Connected:
      return 'connected';
    case HubConnectionState.Connecting:
    case HubConnectionState.Reconnecting:
      return 'connecting';
    default:
      return 'disconnected';
  }
}

export function publishConnectionStatus(status: ConnectionStatus): void {
  connectionStatusSubscribers.forEach((subscriber) => subscriber(status));
}

// SignalR cannot detach onclose/onreconnecting, so register once per connection.
function ensureConnectionStatusTracker(connection: HubConnection): void {
  if (statusTrackedConnections.has(connection)) return;
  statusTrackedConnections.add(connection);

  connection.onreconnecting(() => publishConnectionStatus('connecting'));
  connection.onreconnected(() => publishConnectionStatus('connected'));
  connection.onclose((error?: Error) => publishConnectionStatus(error ? 'error' : 'disconnected'));
}

function ensureAgentMessageDispatcher(connection: HubConnection): void {
  if (dispatchedConnections.has(connection)) return;
  dispatchedConnections.add(connection);

  connection.on(AssistantClientsName.ReceiveAgentMessage, (message: WorkflowEvent) => {
    if (
      message.type === 'workflow_status' &&
      message.data?.message?.toLowerCase() === 'session created'
    ) {
      return;
    }

    agentMessageSubscribers.forEach((subscriber) => {
      try {
        subscriber(message);
      } catch (error) {
        // One failing subscriber must not block delivery to the others.
        console.error('Assistant agent message subscriber failed:', error);
      }
    });
  });
}
