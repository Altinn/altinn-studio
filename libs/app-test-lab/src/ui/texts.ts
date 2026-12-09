import type { AppHealth } from '../domain/health.ts';
import type { FailureCategory, FindingKind, ResultStatus } from '../domain/results.ts';
import type { RunStatus } from '../domain/run.ts';

export type TagColor = 'success' | 'danger' | 'warning' | 'info' | 'neutral';

export const healthText: Record<AppHealth, { label: string; color: TagColor }> = {
  passed: { label: 'Bestått', color: 'success' },
  failed: { label: 'Feilet', color: 'danger' },
  flaky: { label: 'Ustabil', color: 'warning' },
  'not-runnable': { label: 'Kan ikke kjøres her', color: 'neutral' },
  untested: { label: 'Ikke testet', color: 'neutral' },
};

export const resultText: Record<ResultStatus, { label: string; color: TagColor }> = {
  queued: { label: 'I kø', color: 'neutral' },
  building: { label: 'Bygger', color: 'info' },
  starting: { label: 'Starter', color: 'info' },
  testing: { label: 'Tester', color: 'info' },
  passed: { label: 'Bestått', color: 'success' },
  failed: { label: 'Feilet', color: 'danger' },
  skipped: { label: 'Kan ikke kjøres her', color: 'neutral' },
  cancelled: { label: 'Avbrutt', color: 'neutral' },
};

export const runText: Record<RunStatus, { label: string; color: TagColor }> = {
  queued: { label: 'I kø', color: 'neutral' },
  running: { label: 'Pågår', color: 'info' },
  finished: { label: 'Ferdig', color: 'success' },
  cancelled: { label: 'Avbrutt', color: 'warning' },
  aborted: { label: 'Stanset av omstart', color: 'warning' },
};

export const categoryText: Record<FailureCategory, string> = {
  build: 'Bygget feilet',
  start: 'Appen startet ikke',
  access: 'Innlogging eller tilgang',
  'page-error': 'Feil på siden',
  'oracle-mismatch': 'Avvik fra orakelet',
  infrastructure: 'Testoppsett eller tidsavbrudd',
};

export const findingText: Record<FindingKind, string> = {
  mismatch: 'Vises eller skjules mot det orakelet venter',
  'page-problem': 'Konsollfeil eller 5xx-svar',
  'explained-mismatch': 'Avvik som en feil i appen forklarer',
  'app-defect': 'Feil i appens oppsett',
};

const dateTime = new Intl.DateTimeFormat('nb-NO', { dateStyle: 'short', timeStyle: 'short' });
const number = new Intl.NumberFormat('nb-NO');
const percent = new Intl.NumberFormat('nb-NO', { style: 'percent', maximumFractionDigits: 1 });

export const formatDateTime = (iso?: string) => (iso ? dateTime.format(new Date(iso)) : '–');
export const formatNumber = (value: number) => number.format(value);
export const formatShare = (part: number, whole: number) =>
  percent.format(whole === 0 ? 0 : part / whole);

export function formatDuration(from?: string, to?: string): string {
  if (!from) {
    return '–';
  }
  const seconds = Math.round(((to ? Date.parse(to) : Date.now()) - Date.parse(from)) / 1000);
  const minutes = Math.floor(seconds / 60);
  return minutes > 0 ? `${minutes} min ${seconds % 60} s` : `${seconds} s`;
}

export const pluralApps = (count: number) =>
  `${formatNumber(count)} ${count === 1 ? 'app' : 'apper'}`;
