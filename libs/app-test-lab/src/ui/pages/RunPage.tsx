import { Details, Paragraph, Table, Tag } from '@digdir/designsystemet-react';

import type { ResultStatus } from '../../domain/results.ts';
import { doneCount } from '../../domain/run.ts';
import { type RunReport, api } from '../api.ts';
import { Cause, pagesPassed } from '../components/Cause.tsx';
import { Findings } from '../components/Findings.tsx';
import { Loading, PageTitle, Section } from '../components/Layout.tsx';
import { ResultBar } from '../components/ResultBar.tsx';
import { RunProgress } from '../components/RunProgress.tsx';
import { useLive } from '../live.ts';
import { hrefs } from '../route.ts';
import { formatDateTime, pluralApps, resultText } from '../texts.ts';

/** Failures first, then the apps in progress, so that what needs a look is at the top. */
const ORDER: ResultStatus[] = [
  'failed',
  'testing',
  'starting',
  'building',
  'queued',
  'passed',
  'skipped',
  'cancelled',
];

type ResultWithFindings = RunReport['results'][number];

function ResultRow({ result }: { result: ResultWithFindings }) {
  const status = resultText[result.status];
  return (
    <Table.Row>
      <Table.Cell>
        <a href={hrefs.app(result.appId)}>{result.appId}</a>
      </Table.Cell>
      <Table.Cell>
        <Tag data-color={status.color}>{status.label}</Tag>
      </Table.Cell>
      <Table.Cell className='lab-number'>{pagesPassed(result)}</Table.Cell>
      <Table.Cell>
        <Cause result={result} />
        {result.findings.length > 0 && (
          <Details data-size='sm'>
            <Details.Summary>Funn ({result.findings.length})</Details.Summary>
            <Details.Content>
              <Findings findings={result.findings} />
            </Details.Content>
          </Details>
        )}
      </Table.Cell>
      <Table.Cell className='lab-number'>{result.seconds ? `${result.seconds} s` : '–'}</Table.Cell>
    </Table.Row>
  );
}

export function RunPage({ runId }: { runId: number }) {
  const report = useLive(() => api.run(runId), [runId]);
  if (!report.data) {
    return <Loading error={report.error} />;
  }
  const { run, results } = report.data;
  const sorted = results.toSorted((a, b) => ORDER.indexOf(a.status) - ORDER.indexOf(b.status));
  return (
    <>
      <PageTitle
        title={`Kjøring #${run.id}`}
        subtitle={`${run.selection} · ${pluralApps(run.total)} · røyktest · opprettet ${formatDateTime(run.createdAt)}`}
      />
      <RunProgress run={run} />
      {doneCount(run.counts) > 0 && <ResultBar counts={run.counts} />}
      <Section id='resultater-tittel' title='Resultater'>
        <div className='lab-scroll'>
          <Table data-size='sm' className='lab-table'>
            <Table.Head>
              <Table.Row>
                <Table.HeaderCell>App</Table.HeaderCell>
                <Table.HeaderCell>Status</Table.HeaderCell>
                <Table.HeaderCell>Sider uten feil</Table.HeaderCell>
                <Table.HeaderCell>Årsak</Table.HeaderCell>
                <Table.HeaderCell>Tid</Table.HeaderCell>
              </Table.Row>
            </Table.Head>
            <Table.Body>
              {sorted.map((result) => (
                <ResultRow key={result.id} result={result} />
              ))}
            </Table.Body>
          </Table>
        </div>
        {results.length === 0 && (
          <Paragraph className='lab-subtle'>Ingen apper i kjøringen.</Paragraph>
        )}
      </Section>
    </>
  );
}
