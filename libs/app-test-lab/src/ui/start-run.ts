import { useState } from 'react';

import { type Selection, api } from './api.ts';
import { hrefs, navigate } from './route.ts';

export interface StartRun {
  start: (selection: Selection) => void;
  starting: boolean;
  error?: string;
}

/** Starts a run and opens it, or keeps the reason it could not start. */
export function useStartRun(): StartRun {
  const [starting, setStarting] = useState(false);
  const [error, setError] = useState<string>();
  const start = (selection: Selection) => {
    setStarting(true);
    setError(undefined);
    api
      .startRun(selection)
      .then((run) => navigate(hrefs.run(run.id)))
      .catch((reason: Error) => setError(reason.message))
      .finally(() => setStarting(false));
  };
  return { start, starting, error };
}
