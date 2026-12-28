import { useEffect, useRef, useCallback, useState } from 'react';
import type { HubConnection } from '@microsoft/signalr';
import { WSConnector } from 'app-shared/websockets/WSConnector';
import { assistantWebSocketHub } from 'app-shared/api/paths';
import type { WorkflowEvent, ConnectionStatus } from '@designer/assistant';
import {
  AssistantClientsName,
  publishConnectionStatus,
  readConnectionStatus,
  subscribeToAssistantConnection,
} from './assistantConnection';

const ASSISTANT_CONNECTION_INDEX = 0; // WSConnector uses single connection for assistant hub

export interface UseAssistantWebSocketResult {
  connectionStatus: 'connected' | 'connecting' | 'disconnected' | 'error';
  onAgentMessage: (callback: (message: WorkflowEvent) => void) => void;
}

export const useAssistantWebSocket = (): UseAssistantWebSocketResult => {
  const [connectionStatus, setConnectionStatus] = useState<ConnectionStatus>('connecting');
  const messageCallbackRef = useRef<((message: WorkflowEvent) => void) | null>(null);

  useEffect(() => {
    // One shared connection per browser tab (WSConnector.getInstance is keyed by hub URL).
    const wsInstance = WSConnector.getInstance(
      [assistantWebSocketHub()],
      [AssistantClientsName.ReceiveAgentMessage],
    );

    const connection = getAssistantSignalRConnection(wsInstance);
    if (!connection) return undefined;

    const unsubscribe = subscribeToAssistantConnection(
      connection,
      (message) => messageCallbackRef.current?.(message),
      setConnectionStatus,
    );
    setConnectionStatus(readConnectionStatus(connection));
    // The initial start fires no lifecycle callback, so settle the status once it resolves.
    wsInstance
      .whenStarted?.()
      .then(() => publishConnectionStatus(readConnectionStatus(connection)));

    return unsubscribe;
  }, []);

  const onAgentMessage = useCallback((callback: (message: WorkflowEvent) => void) => {
    messageCallbackRef.current = callback;
  }, []);

  return {
    connectionStatus,
    onAgentMessage,
  };
};

// WSConnector keeps its connections private.
function getAssistantSignalRConnection(wsInstance: WSConnector): HubConnection | undefined {
  const { connections } = wsInstance as unknown as { connections?: HubConnection[] };
  return connections?.[ASSISTANT_CONNECTION_INDEX];
}
