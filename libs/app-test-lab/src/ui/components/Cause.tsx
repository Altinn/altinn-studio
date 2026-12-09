import { Paragraph } from '@digdir/designsystemet-react';

import type { AppResult } from '../../domain/run.ts';
import { categoryText } from '../texts.ts';

const SHORT_REASON_CHARACTERS = 160;

const shortened = (text: string) =>
  text.length > SHORT_REASON_CHARACTERS ? `${text.slice(0, SHORT_REASON_CHARACTERS)}…` : text;

export const pagesPassed = (result?: AppResult) =>
  result?.pagesChecked ? `${result.pagesClean} av ${result.pagesChecked} sider` : '–';

/** Why an app failed or could not run: the category, then the message that says it. */
export function Cause({ result, fallback }: { result?: AppResult; fallback?: string }) {
  const reason = result?.reason ?? fallback;
  if (!result?.category && !reason) {
    return <span className='lab-subtle'>–</span>;
  }
  return (
    <div>
      {result?.category && (
        <Paragraph data-size='sm'>
          <strong>{categoryText[result.category]}</strong>
        </Paragraph>
      )}
      {reason && (
        <Paragraph data-size='xs' className='lab-subtle' title={reason}>
          {shortened(reason)}
        </Paragraph>
      )}
    </div>
  );
}
