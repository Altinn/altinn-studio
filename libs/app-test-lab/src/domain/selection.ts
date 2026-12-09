import type { CatalogApp } from './catalog.ts';
import type { AppHealth } from './health.ts';

export type Selection =
  | { kind: 'all' }
  | { kind: 'failed' }
  | { kind: 'org'; org: string }
  | { kind: 'search'; query: string }
  | { kind: 'app'; id: string }
  | { kind: 'apps'; ids: readonly string[] };

export const matchesSearch = (app: CatalogApp, query: string): boolean =>
  app.id.toLowerCase().includes(query.trim().toLowerCase());

/** The apps a run covers, in catalog order. */
export function selectApps(
  catalog: readonly CatalogApp[],
  healthOf: (app: CatalogApp) => AppHealth,
  selection: Selection,
): CatalogApp[] {
  switch (selection.kind) {
    case 'all':
      return [...catalog];
    case 'failed':
      return catalog.filter((app) => healthOf(app) === 'failed');
    case 'org':
      return catalog.filter((app) => app.org === selection.org);
    case 'search':
      return catalog.filter((app) => matchesSearch(app, selection.query));
    case 'app':
      return catalog.filter((app) => app.id === selection.id);
    case 'apps':
      return catalog.filter((app) => selection.ids.includes(app.id));
  }
}

export function describeSelection(selection: Selection): string {
  switch (selection.kind) {
    case 'all':
      return 'Alle apper';
    case 'failed':
      return 'Apper som feilet';
    case 'org':
      return `Tjenesteeier ${selection.org}`;
    case 'search':
      return `Søk etter «${selection.query.trim()}»`;
    case 'app':
      return selection.id;
    case 'apps':
      return `${selection.ids.length} valgte apper`;
  }
}

export function isSelection(value: unknown): value is Selection {
  if (typeof value !== 'object' || value === null) {
    return false;
  }
  const candidate = value as Record<string, unknown>;
  switch (candidate.kind) {
    case 'all':
    case 'failed':
      return true;
    case 'org':
      return typeof candidate.org === 'string';
    case 'search':
      return typeof candidate.query === 'string' && candidate.query.trim() !== '';
    case 'app':
      return typeof candidate.id === 'string';
    case 'apps':
      return Array.isArray(candidate.ids) && candidate.ids.every((id) => typeof id === 'string');
    default:
      return false;
  }
}
