import { useCallback, useEffect, useRef, useState } from 'react';

/** Reloads at most this often while a run reports progress. */
const RELOAD_INTERVAL_MS = 1000;

const listeners = new Set<() => void>();
let events: EventSource | undefined;

function onLabEvent(listener: () => void): () => void {
  events ??= new EventSource('/api/events');
  events.onmessage = () => listeners.forEach((notify) => notify());
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export interface Live<T> {
  data?: T;
  error?: string;
  reload: () => void;
}

/** Data from the lab that loads again when a run makes progress. */
export function useLive<T>(load: () => Promise<T>, dependencies: readonly unknown[]): Live<T> {
  const [state, setState] = useState<{ data?: T; error?: string }>({});
  const pending = useRef<ReturnType<typeof setTimeout>>(undefined);
  const stableLoad = useCallback(load, dependencies);

  const reload = useCallback(() => {
    stableLoad().then(
      (data) => setState({ data }),
      (error: Error) => setState((previous) => ({ ...previous, error: error.message })),
    );
  }, [stableLoad]);

  useEffect(() => {
    reload();
    const unsubscribe = onLabEvent(() => {
      pending.current ??= setTimeout(() => {
        pending.current = undefined;
        reload();
      }, RELOAD_INTERVAL_MS);
    });
    return () => {
      unsubscribe();
      clearTimeout(pending.current);
      pending.current = undefined;
    };
  }, [reload]);

  return { ...state, reload };
}
