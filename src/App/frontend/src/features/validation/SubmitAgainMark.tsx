import { Lang } from 'src/features/language/Lang';
import { isCheckedOnlyOnSubmit } from 'src/features/validation/utils';
import type { BaseValidation } from 'src/features/validation';

/**
 * Saving does not check these errors again, so the user needs to know that submitting does.
 */
export function SubmitAgainMark({ validation }: { validation: BaseValidation }) {
  if (!isCheckedOnlyOnSubmit(validation)) {
    return null;
  }
  return (
    <>
      {' '}
      <Lang id='validation.submit_again' />
    </>
  );
}
