import { BackendValidationSeverity } from 'src/features/validation';
import {
  getIndexedComponentId,
  getValidationIssueMessage,
  hasSavedValueChanged,
  mapBackendIssuesToComponentValidations,
  mapBackendIssuesToFieldValidations,
  mapBackendIssuesToTaskValidations,
  moveIssueWithItsRows,
} from 'src/features/validation/backendValidation/backendValidationUtils';
import { updateIncrementalValidations } from 'src/features/validation/backendValidation/useUpdateIncrementalValidations';
import type { BackendValidationIssue } from 'src/features/validation';

function issue(overrides: Partial<BackendValidationIssue>): BackendValidationIssue {
  return {
    dataElementId: 'data-element',
    severity: BackendValidationSeverity.Error,
    source: 'Custom',
    customTextKey: 'message',
    ...overrides,
  };
}

describe('getIndexedComponentId', () => {
  it('returns undefined when the issue is not linked to a component', () => {
    expect(getIndexedComponentId(issue({ field: 'a' }))).toBeUndefined();
  });

  it('returns the component id when there are no row indexes', () => {
    expect(getIndexedComponentId(issue({ componentId: 'input' }))).toBe('input');
    expect(getIndexedComponentId(issue({ componentId: 'input', rowIndexes: [] }))).toBe('input');
  });

  it('appends row indexes like indexed node ids', () => {
    expect(getIndexedComponentId(issue({ componentId: 'input', rowIndexes: [2, 0] }))).toBe('input-2-0');
  });
});

describe('mapping backend issues', () => {
  afterEach(() => vi.restoreAllMocks());

  const fieldOnly = issue({ field: 'group[1].name', customTextKey: 'field-only' });
  const fieldAndComponent = issue({
    field: 'group[1].name',
    componentId: 'name',
    rowIndexes: [1],
    customTextKey: 'field-and-component',
  });
  const componentOnly = issue({ componentId: 'name', rowIndexes: [1], customTextKey: 'component-only' });
  const taskOnly = issue({ customTextKey: 'task-only' });
  const all = [fieldOnly, fieldAndComponent, componentOnly, taskOnly];

  it('maps issues with a field to field validations, keeping the indexed component id', () => {
    const validations = mapBackendIssuesToFieldValidations(all);
    expect(validations.map((v) => [v.message.key, v.componentId])).toEqual([
      ['field-only', undefined],
      ['field-and-component', 'name-1'],
    ]);
  });

  it('maps issues linked to a component without a field to component validations', () => {
    const validations = mapBackendIssuesToComponentValidations(all);
    expect(validations).toHaveLength(1);
    expect(validations[0]).toMatchObject({
      componentId: 'name-1',
      dataElementId: 'data-element',
      message: { key: 'component-only' },
      severity: 'error',
    });
    expect(validations[0].backendValidationId).toEqual(expect.any(String));
  });

  it('maps issues linked to a component with a field but no data element to component validations', () => {
    const validations = mapBackendIssuesToComponentValidations([
      issue({ field: 'a', dataElementId: undefined, componentId: 'input' }),
    ]);
    expect(validations.map((v) => v.componentId)).toEqual(['input']);
  });

  it('maps issues without field and component to task validations', () => {
    const validations = mapBackendIssuesToTaskValidations(all);
    expect(validations.map((v) => v.message.key)).toEqual(['task-only']);
  });

  it('maps issues with a field but no data element or component to task validations only, with a warning', () => {
    const logWarnOnce = vi.spyOn(window, 'logWarnOnce').mockImplementation(() => {});
    const fieldWithoutDataElement = issue({ field: 'a', dataElementId: undefined, customTextKey: 'unplaced' });
    expect(mapBackendIssuesToFieldValidations([fieldWithoutDataElement])).toEqual([]);
    expect(mapBackendIssuesToComponentValidations([fieldWithoutDataElement])).toEqual([]);
    expect(mapBackendIssuesToTaskValidations([fieldWithoutDataElement]).map((v) => v.message.key)).toEqual([
      'unplaced',
    ]);
    expect(logWarnOnce).toHaveBeenCalledWith(
      expect.stringContaining("'Custom' returned an issue with Field 'a' but no DataElementId"),
    );
  });

  it('does not map issues with a field and a component but no data element to task validations', () => {
    const validations = mapBackendIssuesToTaskValidations([
      issue({ field: 'a', dataElementId: undefined, componentId: 'input' }),
    ]);
    expect(validations).toEqual([]);
  });
});

describe('updateIncrementalValidations', () => {
  it('keeps the component link of field validations from validators that did not run on save', () => {
    const update = vi.fn();
    updateIncrementalValidations(
      { Patched: [issue({ source: 'Patched', field: 'other', customTextKey: 'patched' })] },
      [issue({ source: 'Kept', field: 'group[1].name', componentId: 'name', rowIndexes: [1], customTextKey: 'kept' })],
      update,
      [],
    );

    expect(update).toHaveBeenCalledTimes(1);
    const backendValidations = update.mock.calls[0][0];
    expect(backendValidations['data-element']['group[1].name']).toEqual([
      expect.objectContaining({
        componentId: 'name-1',
        message: { key: 'kept', customTextParameters: undefined, fallback: 'kept' },
      }),
    ]);
    expect(backendValidations['data-element'].other).toEqual([
      expect.not.objectContaining({ componentId: expect.anything() }),
    ]);
  });

  it('replaces component validations from validators that ran on save, and keeps the others', () => {
    const update = vi.fn();
    updateIncrementalValidations(
      {
        Patched: [issue({ source: 'Patched', componentId: 'patched', customTextKey: 'new' })],
      },
      [
        issue({ source: 'Patched', componentId: 'patched', customTextKey: 'old' }),
        issue({ source: 'Kept', componentId: 'kept', customTextKey: 'kept' }),
      ],
      update,
      [],
    );

    expect(update).toHaveBeenCalledTimes(1);
    const componentValidations = update.mock.calls[0][3];
    expect(componentValidations.map((v) => [v.componentId, v.message.key])).toEqual([
      ['kept', 'kept'],
      ['patched', 'new'],
    ]);
  });

  it('leaves the field validations alone when no validator ran on the save', () => {
    const update = vi.fn();
    updateIncrementalValidations(
      {},
      [issue({ source: 'Kept', field: 'group[1].name', customTextKey: 'kept' })],
      update,
      [],
    );

    expect(update).toHaveBeenCalledTimes(1);
    expect(update.mock.calls[0][0]).toBeUndefined();
  });

  it('writes the field validations of issues that moved with their rows', () => {
    const update = vi.fn();
    updateIncrementalValidations(
      { Patched: [] },
      [issue({ source: 'Kept', field: 'group[2].name', customTextKey: 'kept' })],
      update,
      [],
      (kept) => ({ ...kept, field: 'group[1].name' }),
    );

    const backendValidations = update.mock.calls[0][0];
    expect(Object.keys(backendValidations['data-element'])).toEqual(['group[1].name']);
    expect(update.mock.calls[0][4]).toEqual([expect.objectContaining({ field: 'group[1].name' })]);
  });

  it('removes issues whose row was deleted', () => {
    const update = vi.fn();
    updateIncrementalValidations(
      { Patched: [] },
      [issue({ source: 'Kept', field: 'group[2].name', customTextKey: 'kept' })],
      update,
      [],
      () => undefined,
    );

    expect(update.mock.calls[0][0]['data-element']).toBeUndefined();
    expect(update.mock.calls[0][4]).toEqual([]);
  });
});

describe('moveIssueWithItsRows', () => {
  const row = (id: string, extra: object = {}) => ({ altinnRowId: id, ...extra });
  const before = { group: [row('a'), row('b'), row('c')] };
  const move = (field: string, after: object, overrides: Partial<BackendValidationIssue> = {}) =>
    moveIssueWithItsRows(issue({ field, ...overrides }), before, after);

  it('moves the field to the new index when a row before it is deleted', () => {
    expect(move('group[2].name', { group: [row('b'), row('c')] })?.field).toBe('group[1].name');
  });

  it('moves the field to the new index when a row is inserted before it', () => {
    expect(move('group[1].name', { group: [row('a'), row('new'), row('b'), row('c')] })?.field).toBe('group[2].name');
  });

  it('removes the issue when its row is deleted', () => {
    expect(move('group[1].name', { group: [row('a'), row('c')] })).toBeUndefined();
    expect(move('group[1].name', {})).toBeUndefined();
  });

  it('follows each level of nested rows', () => {
    const nestedBefore = {
      group: [row('a', { sub: [row('a1')] }), row('b', { sub: [row('b1'), row('b2')] })],
    };
    const nestedAfter = { group: [row('b', { sub: [row('b2')] })] };
    expect(moveIssueWithItsRows(issue({ field: 'group[1].sub[1].name' }), nestedBefore, nestedAfter)?.field).toBe(
      'group[0].sub[0].name',
    );
  });

  it('moves the row indexes of the component along with the field', () => {
    const moved = move('group[2].name', { group: [row('b'), row('c')] }, { componentId: 'name', rowIndexes: [2] });
    expect(moved).toMatchObject({ field: 'group[1].name', componentId: 'name', rowIndexes: [1] });
  });

  it('moves the row indexes of the component when its field is in a list inside the row', () => {
    const moved = move('group[2].tags[0]', { group: [row('b'), row('c')] }, { componentId: 'tags', rowIndexes: [2] });
    expect(moved).toMatchObject({ field: 'group[1].tags[0]', rowIndexes: [1] });
  });

  it('keeps the row indexes of the component when they point to other rows than the field', () => {
    const moved = move('group[2].name', { group: [row('b'), row('c')] }, { componentId: 'other', rowIndexes: [0] });
    expect(moved).toMatchObject({ field: 'group[1].name', rowIndexes: [0] });
  });

  it('returns the same issue when its rows did not move', () => {
    const unmoved = issue({ field: 'group[1].name' });
    expect(moveIssueWithItsRows(unmoved, before, { group: [row('a'), row('b')] })).toBe(unmoved);
  });

  it('keeps the field when the rows have no row ids, or the data is not loaded', () => {
    const inList = issue({ field: 'list[1]' });
    expect(moveIssueWithItsRows(inList, { list: ['x', 'y'] }, { list: ['y'] })).toBe(inList);
    const inGroup = issue({ field: 'group[1].name' });
    expect(moveIssueWithItsRows(inGroup, undefined, before)).toBe(inGroup);
  });
});

describe('hasSavedValueChanged', () => {
  const row = (id: string, v: string) => ({ altinnRowId: id, v });
  const before = { sum: 10, name: 'a', rows: [row('1', 'x'), row('2', 'y')] };
  const changed = (field: string, after: object | undefined, movedField = field) =>
    hasSavedValueChanged(issue({ field }), issue({ field: movedField }), before, after);

  it('is false when the value at the field is the same', () => {
    expect(changed('sum', { ...before, name: 'b' })).toBe(false);
  });

  it('is true when the value at the field changed', () => {
    expect(changed('sum', { ...before, sum: 12 })).toBe(true);
  });

  it('compares the value in the same row after the row moved', () => {
    expect(changed('rows[1].v', { ...before, rows: [row('2', 'y')] }, 'rows[0].v')).toBe(false);
    expect(changed('rows[1].v', { ...before, rows: [row('2', 'z')] }, 'rows[0].v')).toBe(true);
  });

  it('is false for data that the form has not loaded', () => {
    expect(hasSavedValueChanged(issue({ field: 'sum' }), issue({ field: 'sum' }), undefined, undefined)).toBe(false);
  });
});

describe('getValidationIssueMessage', () => {
  it('uses the custom text key with its parameters, and the description as fallback', () => {
    expect(
      getValidationIssueMessage(
        messageIssue({ customTextKey: 'my.text', customTextParameters: { a: 'b' }, description: 'Translated' }),
      ),
    ).toEqual({ key: 'my.text', customTextParameters: { a: 'b' }, fallback: 'Translated' });
  });

  it('uses the custom text key for backend texts too', () => {
    expect(
      getValidationIssueMessage(
        messageIssue({ customTextKey: 'validation_errors.xsd', description: 'Et felt bryter reglene satt av XSD.' }),
      ),
    ).toEqual({
      key: 'validation_errors.xsd',
      customTextParameters: undefined,
      fallback: 'Et felt bryter reglene satt av XSD.',
    });
  });

  it('shows the description as it is when there is no key', () => {
    expect(getValidationIssueMessage(messageIssue({ description: 'Some message', code: 'SomeCode' }))).toEqual({
      key: undefined,
      fallback: 'Some message',
    });
  });

  it('falls back to the code', () => {
    expect(getValidationIssueMessage(messageIssue({ code: 'SomeCode' }))).toEqual({
      key: undefined,
      fallback: 'SomeCode',
    });
  });
});

function messageIssue(overrides: Partial<BackendValidationIssue>): BackendValidationIssue {
  return {
    dataElementId: 'data-element',
    severity: BackendValidationSeverity.Error,
    source: 'Custom',
    ...overrides,
  };
}
