import { Paragraph } from '@digdir/designsystemet-react';

import type { StatusCounts } from '../../domain/run.ts';
import { formatShare } from '../texts.ts';

const segments = [
  { status: 'passed', label: 'Bestått', className: 'lab-passed' },
  { status: 'failed', label: 'Feilet', className: 'lab-failed' },
  { status: 'skipped', label: 'Kan ikke kjøres her', className: 'lab-skipped' },
] as const;

/** How the apps of a run did, as one bar split by outcome. */
export function ResultBar({ counts }: { counts: StatusCounts }) {
  const total = segments.reduce((sum, segment) => sum + counts[segment.status], 0);
  const described = segments.map(
    (segment) =>
      `${segment.label} ${counts[segment.status]} (${formatShare(counts[segment.status], total)})`,
  );
  return (
    <div className='lab-stack'>
      <div role='img' aria-label={described.join(', ')} className='lab-bar'>
        {segments.map((segment) => (
          <div
            key={segment.status}
            className={segment.className}
            style={{ width: `${total === 0 ? 0 : (counts[segment.status] / total) * 100}%` }}
          />
        ))}
      </div>
      <div className='lab-row' aria-hidden='true'>
        {segments.map((segment, index) => (
          <div key={segment.status} className='lab-row'>
            <span className={`lab-swatch ${segment.className}`} />
            <Paragraph data-size='sm'>{described[index]}</Paragraph>
          </div>
        ))}
      </div>
    </div>
  );
}
