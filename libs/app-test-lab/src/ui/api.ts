import type { AppReport, Overview, RunReport } from '../application/lab.ts';
import type { AppStanding } from '../domain/health.ts';
import type { Run } from '../domain/run.ts';
import type { Selection } from '../domain/selection.ts';

export type { AppReport, AppStanding, Overview, Run, RunReport, Selection };

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, init);
  if (!response.ok) {
    const problem = (await response.json().catch(() => ({}))) as { detail?: string };
    throw new Error(problem.detail ?? `Labben svarte ${response.status}.`);
  }
  return (response.status === 204 ? undefined : await response.json()) as T;
}

const post = <T>(path: string, body: unknown) =>
  request<T>(path, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify(body),
  });

export const api = {
  overview: () => request<Overview>('/api/overview'),
  apps: () => request<AppStanding[]>('/api/apps'),
  app: (appId: string) => request<AppReport>(`/api/apps/${appId}`),
  runs: () => request<Run[]>('/api/runs'),
  run: (runId: number) => request<RunReport>(`/api/runs/${runId}`),
  startRun: (selection: Selection) => post<Run>('/api/runs', { selection }),
  cancelRun: (runId: number) => post<void>(`/api/runs/${runId}/cancel`, {}),
};
