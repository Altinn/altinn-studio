import { describe, expect, it } from 'vitest';

import { buildAppMap } from './app-map/app-map.ts';
import type { Facts } from './expressions/facts.ts';
import {
  chooseMove,
  type FillContext,
  nextFields,
  type Options,
  outcomeOfFailedMove,
  planBrowserFill,
  planExtras,
  planRetry,
  planRows,
  planSubform,
  subformsOn,
  validationMessages,
} from './fill-plan.ts';
import type { LayoutComponent } from './layout/layout.ts';

const map = buildAppMap({
  metadata: {
    id: 'ttd/app',
    dataTypes: [
      { id: 'model' },
      { id: 'entry', minCount: 1 },
      { id: 'vedlegg', allowedContentTypes: ['application/pdf'] },
    ],
  },
  layoutSets: [
    {
      id: 'form',
      dataType: 'model',
      tasks: ['Task_1'],
      settings: { pages: { order: ['person', 'more', 'send'] } },
      layouts: {
        person: {
          data: {
            layout: [
              { id: 'name', type: 'Input', dataModelBindings: { simpleBinding: 'Person.Name' } },
              {
                id: 'status',
                type: 'RadioButtons',
                dataModelBindings: { simpleBinding: 'Person.Status' },
              },
              {
                id: 'nickname',
                type: 'Input',
                readOnly: true,
                dataModelBindings: { simpleBinding: 'Person.Nickname' },
              },
              {
                id: 'orgName',
                type: 'Input',
                readOnly: true,
                required: true,
                dataModelBindings: { simpleBinding: 'Person.OrgName' },
              },
              {
                id: 'spouse',
                type: 'Input',
                hidden: ['notEquals', ['dataModel', 'Person.Status'], 'gift'],
                dataModelBindings: { simpleBinding: 'Person.Spouse' },
              },
              {
                id: 'address',
                type: 'Address',
                dataModelBindings: { address: 'Person.Street', zipCode: 'Person.Zip' },
              },
              { id: 'vedlegg', type: 'FileUpload', minNumberOfAttachments: 2 },
              { id: 'nav', type: 'NavigationButtons' },
            ],
          },
        },
        more: {
          data: {
            layout: [
              {
                id: 'children',
                type: 'RepeatingGroup',
                minCount: 1,
                dataModelBindings: { group: 'Children' },
                children: ['childName', 'childAge'],
              },
              {
                id: 'childName',
                type: 'Input',
                required: true,
                dataModelBindings: { simpleBinding: 'Children.Name' },
              },
              {
                id: 'childAge',
                type: 'Input',
                dataModelBindings: { simpleBinding: 'Children.Age' },
              },
              { id: 'entries', type: 'Subform', layoutSet: 'entry-set' },
              { id: 'nav2', type: 'NavigationButtons' },
            ],
          },
        },
        send: {
          data: {
            layout: [
              {
                id: 'submit',
                type: 'Button',
                hidden: ['equals', ['dataModel', 'Person.Name'], 'Blokkert'],
              },
            ],
          },
        },
      },
    },
    {
      id: 'entry-set',
      dataType: 'entry',
      tasks: [],
      settings: {},
      layouts: {
        entry: {
          data: {
            layout: [
              {
                id: 'title',
                type: 'Input',
                required: true,
                dataModelBindings: { simpleBinding: 'Title' },
              },
              { id: 'note', type: 'Input', dataModelBindings: { simpleBinding: 'Note' } },
            ],
          },
        },
      },
    },
  ],
  textResources: {},
  codeLists: {},
});
const [set] = map.layoutSets;

const factsWith = (
  model: Record<string, unknown>,
  currentPage: string,
  instance?: Facts['instance'],
): Facts => ({
  layout: set.layout,
  currentPage,
  data: { defaultDataType: 'model', models: { model } },
  ...(instance ? { instance } : {}),
});

const statusOptions: Options = [
  { value: 'gift', label: 'Gift' },
  { value: 'ugift', label: 'Ugift' },
];

/** A context whose lookup answers with the options given, by component id, and notes which were asked for. */
function contextWith(facts: Facts, options: Record<string, Options> = {}) {
  const asked: string[] = [];
  const context: FillContext = {
    map,
    oracle: { set, facts },
    options: (component: LayoutComponent) => {
      asked.push(component.id);
      return options[component.id];
    },
  };
  return { context, asked };
}

describe('the fields to fill in', () => {
  it('are the shown, empty fields a user can change, outside the ones tried already', () => {
    const facts = factsWith({ Person: { Name: 'Ola' } }, 'person');
    const fields = nextFields({ set, facts }, 'person', new Set(['Person.Status']));
    // name has a value, nickname and orgName are read-only, spouse is hidden and Address is saved through the API.
    expect(fields.map(({ field }) => field)).toEqual([]);
    expect(nextFields({ set, facts: factsWith({}, 'person') }, 'person', new Set())).toEqual([
      expect.objectContaining({ field: 'Person.Name' }),
      expect.objectContaining({ field: 'Person.Status' }),
    ]);
  });
});

describe('a field filled in in the browser', () => {
  it('asks for the options of a component that chooses one, and then picks one of them', () => {
    const { context } = contextWith(factsWith({}, 'person'));
    expect(planBrowserFill(context, 'person', 'status', 'Person.Status', 0)).toEqual({
      kind: 'needs-options',
      component: expect.objectContaining({ id: 'status' }),
    });
    const withOptions = contextWith(factsWith({}, 'person'), { status: statusOptions }).context;
    const fill = planBrowserFill(withOptions, 'person', 'status', 'Person.Status', 0);
    expect(fill).toMatchObject({ kind: 'fill', generated: { source: 'option' } });
    expect(fill.kind === 'fill' && ['Gift', 'Ugift']).toContain(
      fill.kind === 'fill' && fill.valueText,
    );
  });

  it('is left alone when an earlier answer hid it', () => {
    const { context } = contextWith(factsWith({ Person: { Status: 'ugift' } }, 'person'));
    expect(planBrowserFill(context, 'person', 'spouse', 'Person.Spouse', 0)).toEqual({
      kind: 'gone',
    });
  });
});

describe('what the test does besides filling in fields', () => {
  it('saves required read-only fields and Address through the API, and uploads as many files as it needs', () => {
    const { context } = contextWith(factsWith({}, 'person'));
    const tried = new Set<string>();
    const { plan, needs } = planExtras(context, 'person', tried);
    expect(needs).toEqual([]);
    expect(plan.map((action) => [action.kind, action.check.id])).toEqual([
      ['save', 'orgName'],
      ['save', 'address'],
      ['upload', 'vedlegg'],
    ]);
    const address = plan[1];
    expect(address.kind === 'save' && Object.keys(address.byKey)).toEqual(['address', 'zipCode']);
    const upload = plan[2];
    expect(upload.kind === 'upload' && upload.files?.map(({ name }) => name)).toHaveLength(2);
    // Not the optional read-only nickname, and the fields planned for count as tried.
    expect([...tried].sort()).toEqual(['Person.OrgName', 'Person.Street', 'Person.Zip']);
  });

  it('uploads only what is missing', () => {
    const { context } = contextWith(
      factsWith({}, 'person', { dataTypes: ['vedlegg', 'vedlegg'] } as Facts['instance']),
    );
    const { plan } = planExtras(context, 'person', new Set());
    expect(plan.some((action) => action.kind === 'upload')).toBe(false);
  });

  it('starts a row in a group that asks for one, with every field the row shows', () => {
    const { context } = contextWith(factsWith({}, 'more'));
    const { plan } = planRows(context, 'more', new Set());
    expect(plan).toHaveLength(1);
    expect(plan[0].kind === 'save' && Object.keys(plan[0].values)).toEqual([
      'Children[0].Name',
      'Children[0].Age',
    ]);
  });

  it('fills in only the required fields left empty in the rows there are', () => {
    const { context } = contextWith(factsWith({ Children: [{ Age: 4 }] }, 'more'));
    const { plan } = planRows(context, 'more', new Set());
    expect(plan[0].kind === 'save' && Object.keys(plan[0].values)).toEqual(['Children[0].Name']);
  });

  it('adds an entry to a subform that asks for one, with the fields its layout set requires', () => {
    const { context } = contextWith(factsWith({}, 'more'));
    const [shown] = subformsOn(context, 'more');
    expect(shown).toMatchObject({ entries: 0, minCount: 1 });
    const { plan } = planSubform(context, shown);
    expect(plan).toMatchObject({ kind: 'add-entry', dataType: 'entry' });
    expect(Object.keys(plan?.kind === 'add-entry' ? plan.data : {})).toEqual(['Title']);
  });

  it('fills in the required fields of an entry the app made, and leaves a complete one alone', () => {
    const { context } = contextWith(
      factsWith({}, 'more', { dataTypes: ['entry'] } as Facts['instance']),
    );
    const [shown] = subformsOn(context, 'more');
    expect(planSubform(context, shown, { Note: 'x' }).plan).toMatchObject({
      kind: 'replace-data',
      data: { Note: 'x', Title: expect.any(String) },
    });
    expect(planSubform(context, shown, { Title: 'Ferdig' }).plan).toBeUndefined();
  });
});

describe('after the backend refuses fields', () => {
  it('fills in again in the browser what was filled in there, and saves the rest with the next value', () => {
    const { context } = contextWith(factsWith({}, 'more'));
    const { plan } = planRetry(
      context,
      [{ field: 'Person.Name' }, { field: 'Children[0].Name' }, { field: 'Other', dataType: 'x' }],
      new Map([['Person.Name', 'name']]),
      1,
      new Set(),
    );
    expect(plan.refill).toEqual([{ id: 'name', field: 'Person.Name' }]);
    expect(plan.save).toMatchObject({ kind: 'save', check: { id: 'childName' } });
    expect(Object.keys(plan.save?.kind === 'save' ? plan.save.values : {})).toEqual([
      'Children[0].Name',
    ]);
  });

  it('leaves out the fields filled in again already', () => {
    const { context } = contextWith(factsWith({}, 'person'));
    const { plan } = planRetry(
      context,
      [{ field: 'Person.Name' }],
      new Map([['Person.Name', 'name']]),
      1,
      new Set(['Person.Name']),
    );
    expect(plan).toEqual({ refill: [] });
  });
});

describe('moving on', () => {
  it('goes to the next page with Next, and submits on the last', () => {
    expect(chooseMove({ set, facts: factsWith({}, 'person') }, 'person').action).toBe('next');
    expect(chooseMove({ set, facts: factsWith({}, 'send') }, 'send').action).toBe('submit');
  });

  it('says which rule hides the button when there is no way on', () => {
    const facts = factsWith({ Person: { Name: 'Blokkert' } }, 'send');
    const { action, hiddenButtons } = chooseMove({ set, facts }, 'send');
    expect(action).toBe('none');
    expect(hiddenButtons).toEqual([expect.stringMatching(/^submit is hidden by /)]);
  });

  it('reads the validation messages that stopped it, and ends the run by why it could not move', () => {
    expect(validationMessages('Next stopped with validation errors:\n  Fyll ut navn\n\n')).toEqual([
      'Fyll ut navn',
    ]);
    expect(validationMessages('Timed out')).toBeUndefined();
    expect(outcomeOfFailedMove('next', ['Fyll ut navn'])).toBe('blocked');
    expect(outcomeOfFailedMove('none')).toBe('stuck');
    expect(outcomeOfFailedMove('submit')).toBe('error');
  });
});
