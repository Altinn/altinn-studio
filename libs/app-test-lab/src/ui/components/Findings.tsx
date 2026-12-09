import { ListItem, ListUnordered, Paragraph } from '@digdir/designsystemet-react';

import type { Finding, FindingKind } from '../../domain/results.ts';
import { findingText } from '../texts.ts';

const ORDER: FindingKind[] = ['page-problem', 'mismatch', 'explained-mismatch', 'app-defect'];

/** What the smoke test found, by kind, with the page it found it on. */
export function Findings({ findings }: { findings: Finding[] }) {
  if (findings.length === 0) {
    return <Paragraph className='lab-subtle'>Ingen funn.</Paragraph>;
  }
  const byKind = Map.groupBy(findings, (finding) => finding.kind);
  return (
    <div className='lab-stack'>
      {ORDER.filter((kind) => byKind.has(kind)).map((kind) => (
        <div key={kind} className='lab-stack'>
          <Paragraph data-size='sm'>
            <strong>
              {findingText[kind]} ({byKind.get(kind)!.length})
            </strong>
          </Paragraph>
          <ListUnordered data-size='sm'>
            {byKind.get(kind)!.map((finding, index) => (
              <ListItem key={index}>
                {finding.page && <strong>{finding.page}: </strong>}
                <code>{finding.message}</code>
              </ListItem>
            ))}
          </ListUnordered>
        </div>
      ))}
    </div>
  );
}
