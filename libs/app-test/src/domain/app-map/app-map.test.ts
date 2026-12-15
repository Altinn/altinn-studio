import { describe, expect, it } from 'vitest';

import type { AppFiles, RawLayoutSet } from './app-files.ts';
import { buildAppMap } from './app-map.ts';
import { appMapToMarkdown } from './markdown.ts';

const page = (...layout: object[]) => ({ data: { layout } });

function appWith(set: Partial<RawLayoutSet>): AppFiles {
  return {
    metadata: { id: 'ttd/app', dataTypes: [{ id: 'model', appLogic: {}, taskIds: ['Task_1'] }] },
    layoutSets: [{ id: 'Task_1', tasks: ['Task_1'], settings: {}, layouts: {}, ...set }],
    textResources: {},
    codeLists: {},
  };
}

describe('app map', () => {
  it('orders the pages of a v9 app by its page groups, and reads string bindings in its default data type', () => {
    const map = buildAppMap(
      appWith({
        settings: {
          pages: { groups: [{ order: ['start'] }, { order: ['end'] }] },
          defaultDataType: 'model',
        },
        layouts: {
          end: page(),
          start: page({
            id: 'name',
            type: 'input',
            dataModelBindings: { simpleBinding: 'Person.Name' },
          }),
        },
      }),
    );
    const [set] = map.layoutSets;
    expect(set.pageOrder).toEqual(['start', 'end']);
    expect(set.layout.binding(set.layout.component('name')!)).toEqual({
      dataType: 'model',
      field: 'Person.Name',
    });
    expect(set.layout.component('name')!.type).toBe('Input');
  });

  it('keeps a component id that two pages use on the page app-frontend gets first', () => {
    const map = buildAppMap(
      appWith({
        settings: { pages: { order: ['Side3', '2'] } },
        layouts: {
          Side3_old: page({ id: 'heading', type: 'Header' }, { id: 'old', type: 'Paragraph' }),
          Side3: page({ id: 'heading', type: 'Header' }),
          '10': page({ id: 'nav', type: 'NavigationButtons' }),
          '2': page({ id: 'nav', type: 'NavigationButtons' }),
        },
      }),
    );
    const { layout } = map.layoutSets[0];
    expect(layout.pages.map((p) => p.name)).toEqual(['2', '10', 'Side3', 'Side3_old']);
    expect(layout.pageOf('heading')?.name).toBe('Side3');
    expect(layout.pageOf('nav')?.name).toBe('2');
    expect(layout.page('Side3_old')?.components.map((c) => c.id)).toEqual(['old']);
  });

  it('reports a summary of a page that does not exist as a finding in the app', () => {
    const map = buildAppMap(
      appWith({
        dataType: 'model',
        layouts: {
          summary: page({ id: 'sum', type: 'Summary2', target: { type: 'page', id: 'gone' } }),
        },
      }),
    );
    expect(map.findings).toEqual([
      {
        layoutSet: 'Task_1',
        page: 'summary',
        componentId: 'sum',
        message: 'sum summarizes the page gone, which does not exist',
      },
    ]);
    expect(appMapToMarkdown(map)).toContain('## Findings in the app');
  });

  it('reports every kind of defect it knows, and not a summary of another task', () => {
    const map = buildAppMap(
      appWith({
        dataType: 'model',
        settings: { pages: { order: ['form', 'missing'] } },
        layouts: {
          form: page(
            { id: 'group', type: 'Group', children: ['name', 'ghost'] },
            { id: 'name', type: 'Input' },
            { id: 'old', type: 'Summary', componentRef: 'nowhere' },
            { id: 'new', type: 'Summary2', target: { id: 'nobody' } },
            { id: 'other', type: 'Summary2', target: { id: 'elsewhere', taskId: 'Task_2' } },
          ),
        },
      }),
    );
    expect(map.findings.map((finding) => finding.message)).toEqual([
      'The page order names missing, which has no layout file',
      'group has the child ghost, which does not exist',
      'old summarizes the component nowhere, which does not exist',
      'new summarizes the component nobody, which does not exist',
    ]);
  });
});
