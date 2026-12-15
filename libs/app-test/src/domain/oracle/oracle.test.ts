import { describe, expect, it } from 'vitest';

import { buildAppMap } from '../app-map/app-map.ts';
import type { Facts } from '../expressions/facts.ts';
import { planSmoke, smokeSteps } from '../smoke-plan.ts';
import { explain, ruleResult } from './explain.ts';
import { visibilityOf } from './visibility.ts';

const notMarried = ['notEquals', ['dataModel', 'Person.Status'], 'gift'];

const map = buildAppMap({
  metadata: { id: 'ttd/app' },
  layoutSets: [
    {
      id: 'form',
      dataType: 'model',
      tasks: ['Task_1'],
      settings: { pages: { order: ['person'] } },
      layouts: {
        person: {
          data: {
            layout: [
              {
                id: 'status',
                type: 'RadioButtons',
                dataModelBindings: { simpleBinding: 'Person.Status' },
              },
              { id: 'spouse', type: 'Group', hidden: notMarried, children: ['spouseName'] },
              {
                id: 'spouseName',
                type: 'Input',
                dataModelBindings: { simpleBinding: 'Spouse.Name' },
              },
              {
                id: 'children',
                type: 'RepeatingGroup',
                dataModelBindings: { group: 'Children' },
                children: ['childAge'],
              },
              {
                id: 'childAge',
                type: 'Input',
                dataModelBindings: { simpleBinding: 'Children.Age' },
                hidden: ['lessThan', ['dataModel', 'Children.Age'], 18],
              },
              { id: 'income', type: 'Input', hidden: ['externalApi', 'tax', 'income'] },
              { id: 'legacy', type: 'Input' },
              { id: 'spouseSummary', type: 'Summary', componentRef: 'spouseName' },
              {
                id: 'incomeSummary',
                type: 'Summary2',
                target: { type: 'component', id: 'income' },
              },
              {
                id: 'statusSummary',
                type: 'Summary2',
                hideEmptyFields: true,
                target: { type: 'component', id: 'status' },
              },
            ],
          },
        },
      },
      legacyRules: {
        configuration: {
          data: {
            conditionalRendering: {
              rule: {
                selectedFunction: 'isMarried',
                inputParams: { status: 'Person.Status' },
                selectedAction: 'Show',
                selectedFields: { a: 'legacy' },
              },
            },
          },
        },
        handlerSource: '',
      },
    },
  ],
  textResources: {},
  codeLists: {},
});
const [set] = map.layoutSets;
const factsWith = (data: object): Facts => ({
  data: { defaultDataType: 'model', models: { model: data } },
  layout: set.layout,
});
const isMarried = (_: string, input: Record<string, string | undefined>) => input.status === 'gift';

describe('the oracle', () => {
  it('hides a component when its parent is hidden, and explains why with the values it read', () => {
    const oracle = { set, facts: factsWith({ Person: { Status: 'ugift' } }) };
    expect(visibilityOf(oracle, 'spouseName').visible).toBe(false);
    expect(explain(oracle, 'Spouse.Name')).toContain(
      'spouse: hidden = Person.Status ≠ "gift" (Person.Status is "ugift"), which hides it.',
    );
  });

  it('evaluates a hidden rule in each repeating row by itself', () => {
    const facts = factsWith({ Children: [{ Age: 4 }, { Age: 30 }] });
    const inRow = (row: number) => ({
      set,
      facts: { ...facts, location: { dataType: 'model', field: `Children[${row}]` } },
    });
    expect(visibilityOf(inRow(0), 'childAge').visible).toBe(false);
    expect(visibilityOf(inRow(1), 'childAge').visible).toBe(true);
  });

  it('reports the values a rule read in the row it was evaluated in', () => {
    const facts = factsWith({ Children: [{ Age: 4 }, { Age: 30 }] });
    const oracle = {
      set,
      facts: { ...facts, location: { dataType: 'model', field: 'Children[1]' } },
    };
    const rules = visibilityOf(oracle, 'childAge').reasons.map((reason) =>
      ruleResult(oracle, reason),
    );
    expect(rules.find((rule) => rule.on === 'childAge')).toMatchObject({
      outcome: 'does not hide',
      values: { 'Children[1].Age': 30 },
    });
  });

  it('plans to check the children of a group, but not the rows of a repeating group, which only render when edited', () => {
    const plan = planSmoke(
      set,
      factsWith({ Person: { Status: 'gift' }, Children: [{ Age: 30 }] }),
      isMarried,
    );
    const visible = Object.fromEntries(
      plan[0].components.map((check) => [check.renderedId, check.visible]),
    );
    expect(visible).toEqual({
      status: true,
      spouse: true,
      spouseName: true,
      children: true,
      income: 'unknown',
      legacy: true,
      spouseSummary: true,
      incomeSummary: 'unknown',
      statusSummary: true,
    });
    expect(smokeSteps(plan)).toEqual([
      {
        page: 'person',
        components: {
          status: true,
          spouse: true,
          spouseName: true,
          children: true,
          legacy: true,
          spouseSummary: true,
          statusSummary: true,
        },
      },
    ]);
  });

  it('says in the plan which rule hides a component and why another cannot be decided', () => {
    const plan = planSmoke(set, factsWith({ Person: { Status: 'ugift' } }), isMarried);
    const because = Object.fromEntries(
      plan[0].components.map((check) => [check.renderedId, check.because]),
    );
    expect(because.spouse).toBe('hidden on spouse: Person.Status ≠ "gift"');
    expect(because.spouseName).toBe('hidden on spouse: Person.Status ≠ "gift"');
    expect(because.status).toBeUndefined();
    expect(because.income).toMatch(/cannot be decided/);
  });

  it('hides a Summary or Summary2 when the component it summarises is hidden', () => {
    const unmarried = { set, facts: factsWith({ Person: { Status: 'ugift' } }) };
    const married = { set, facts: factsWith({ Person: { Status: 'gift' } }) };
    expect(visibilityOf(unmarried, 'spouseSummary').visible).toBe(false);
    expect(visibilityOf(married, 'spouseSummary').visible).toBe(true);
    expect(visibilityOf(married, 'incomeSummary').visible).toBe('unknown');
  });

  it('hides a Summary2 with hideEmptyFields when the component it summarises has no value and is not required', () => {
    const withRequired = (required: unknown) => {
      const status = set.layout.component('status')!;
      return {
        ...set,
        layout: {
          ...set.layout,
          component: (id: string) =>
            id === 'status' ? { ...status, required } : set.layout.component(id),
        },
      };
    };
    expect(visibilityOf({ set, facts: factsWith({}) }, 'statusSummary').visible).toBe(false);
    expect(
      visibilityOf({ set, facts: factsWith({ Person: { Status: '' } }) }, 'statusSummary').visible,
    ).toBe(false);
    expect(
      visibilityOf({ set, facts: factsWith({ Person: { Status: 'gift' } }) }, 'statusSummary')
        .visible,
    ).toBe(true);
    expect(
      visibilityOf({ set: withRequired(true), facts: factsWith({}) }, 'statusSummary').visible,
    ).toBe(true);
    expect(
      visibilityOf(
        { set: withRequired(['externalApi', 'a', 'b']), facts: factsWith({}) },
        'statusSummary',
      ).visible,
    ).toBe('unknown');
  });

  it('hides a Summary2 of a page that is hidden or left out of the page order', () => {
    const pages = buildAppMap({
      metadata: { id: 'ttd/app' },
      layoutSets: [
        {
          id: 'form',
          dataType: 'model',
          tasks: ['Task_1'],
          settings: { pages: { order: ['spouse', 'summary'] } },
          layouts: {
            spouse: { data: { hidden: notMarried, layout: [{ id: 'name', type: 'Input' }] } },
            unused: { data: { layout: [{ id: 'other', type: 'Input' }] } },
            summary: {
              data: {
                layout: [
                  { id: 'spouseSummary', type: 'Summary2', target: { type: 'page', id: 'spouse' } },
                  { id: 'unusedSummary', type: 'Summary2', target: { type: 'page', id: 'unused' } },
                ],
              },
            },
          },
        },
      ],
      textResources: {},
      codeLists: {},
    }).layoutSets[0];
    const facts = (status: string): Facts => ({
      data: { defaultDataType: 'model', models: { model: { Person: { Status: status } } } },
      layout: pages.layout,
    });
    expect(visibilityOf({ set: pages, facts: facts('ugift') }, 'spouseSummary').visible).toBe(
      false,
    );
    expect(visibilityOf({ set: pages, facts: facts('gift') }, 'spouseSummary').visible).toBe(true);
    expect(visibilityOf({ set: pages, facts: facts('gift') }, 'unusedSummary').visible).toBe(false);
  });

  it('says it cannot decide instead of guessing', () => {
    const oracle = { set, facts: factsWith({}) };
    expect(visibilityOf(oracle, 'income').visible).toBe('unknown');
    expect(visibilityOf(oracle, 'legacy').visible).toBe('unknown');
    expect(visibilityOf({ ...oracle, runLegacyRule: isMarried }, 'legacy').visible).toBe(false);
  });
});
