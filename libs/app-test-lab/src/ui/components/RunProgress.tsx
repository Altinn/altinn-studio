import { Button, Card, Heading, Paragraph, Tag } from '@digdir/designsystemet-react';

import { type Run, doneCount, isActive } from '../../domain/run.ts';
import { api } from '../api.ts';
import { hrefs } from '../route.ts';
import { formatDuration, formatNumber, runText } from '../texts.ts';

function hintOf(run: Run): string {
  const { building, starting, testing, queued } = run.counts;
  if (run.status === 'queued') {
    return 'Venter på at kjøringen før skal bli ferdig.';
  }
  return isActive(run)
    ? `${building} bygges, ${starting} starter, ${testing} testes og ${queued} venter · ${run.concurrency} apper om gangen · ${formatDuration(run.startedAt)}`
    : `Brukte ${formatDuration(run.startedAt, run.finishedAt)}.`;
}

export function RunProgress({ run, linkToRun }: { run: Run; linkToRun?: boolean }) {
  const done = doneCount(run.counts);
  const percent = run.total === 0 ? 0 : Math.round((done / run.total) * 100);
  const status = runText[run.status];
  const title = `Kjøring #${run.id}`;
  return (
    <Card data-color='neutral'>
      <div className='lab-stack'>
        <div className='lab-row lab-row--spread'>
          <div className='lab-row'>
            <Heading level={2} data-size='xs'>
              {linkToRun ? <a href={hrefs.run(run.id)}>{title}</a> : title}
            </Heading>
            <Tag data-color={status.color}>{status.label}</Tag>
            <Paragraph data-size='sm' className='lab-subtle'>
              {run.selection}
            </Paragraph>
          </div>
          <div className='lab-row'>
            <Paragraph className='lab-number'>
              {formatNumber(done)} av {formatNumber(run.total)} apper ferdig
            </Paragraph>
            {isActive(run) && (
              <Button variant='secondary' data-size='sm' onClick={() => api.cancelRun(run.id)}>
                Avbryt kjøringen
              </Button>
            )}
          </div>
        </div>
        <div
          role='progressbar'
          aria-label={`Fremdrift for ${title.toLowerCase()}`}
          aria-valuemin={0}
          aria-valuemax={100}
          aria-valuenow={percent}
          className='lab-progress'
        >
          <div className='lab-progress__done' style={{ width: `${percent}%` }} />
        </div>
        <Paragraph data-size='sm' className='lab-subtle'>
          {hintOf(run)}
        </Paragraph>
      </div>
    </Card>
  );
}
