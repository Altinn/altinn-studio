import { isCheckedOnlyOnSubmit } from 'src/features/validation/utils';
import { validateSubform } from 'src/layout/Subform/useValidateSubform';
import type { BaseValidation } from 'src/features/validation';
import type { IData } from 'src/types/shared';

describe('validateSubform', () => {
  const elements = [{ id: 'first' }, { id: 'second' }] as IData[];
  const error = (noIncrementalUpdates: boolean): BaseValidation => ({
    message: { key: 'error' },
    severity: 'error',
    source: 'Validator',
    category: 0,
    noIncrementalUpdates,
  });
  const validate = (errors: Record<string, BaseValidation[]>) =>
    validateSubform({
      targetType: 'subform',
      elements,
      errorsInside: (id) => errors[id] ?? [],
      minCount: 0,
      maxCount: 0,
    });

  it('lists the subforms that have errors', () => {
    const [validation] = validate({ second: [error(false)] });
    expect(validation).toMatchObject({ subformDataElementIds: ['second'] });
  });

  it('marks the subform error as checked again only on submit when all errors inside come from validators that do not run on save', () => {
    expect(isCheckedOnlyOnSubmit(validate({ first: [error(true)], second: [error(true)] })[0])).toBe(true);
    expect(isCheckedOnlyOnSubmit(validate({ first: [error(true)], second: [error(false)] })[0])).toBe(false);
  });
});
