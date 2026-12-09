import { Paragraph, Table, Tag } from '@digdir/designsystemet-react';

import { api } from '../api.ts';
import { Loading, PageTitle, Section } from '../components/Layout.tsx';
import { useLive } from '../live.ts';
import { hrefs } from '../route.ts';
import { formatDateTime, formatDuration, formatNumber, runText } from '../texts.ts';

export function RunsPage() {
  const runs = useLive(api.runs, []);
  if (!runs.data) {
    return <Loading error={runs.error} />;
  }
  return (
    <>
      <PageTitle title='Kjøringer' subtitle='Alle kjøringer, den nyeste først.' />
      <Section id='kjoringer-tittel' title='Historikk'>
        {runs.data.length === 0 ? (
          <Paragraph className='lab-subtle'>
            Ingen kjøringer ennå. Start en fra oversikten.
          </Paragraph>
        ) : (
          <div className='lab-scroll'>
            <Table data-size='sm' hover className='lab-table'>
              <Table.Head>
                <Table.Row>
                  <Table.HeaderCell>Kjøring</Table.HeaderCell>
                  <Table.HeaderCell>Valg</Table.HeaderCell>
                  <Table.HeaderCell>Status</Table.HeaderCell>
                  <Table.HeaderCell>Startet</Table.HeaderCell>
                  <Table.HeaderCell>Tid</Table.HeaderCell>
                  <Table.HeaderCell>Apper</Table.HeaderCell>
                  <Table.HeaderCell>Bestått</Table.HeaderCell>
                  <Table.HeaderCell>Feilet</Table.HeaderCell>
                  <Table.HeaderCell>Kan ikke kjøres her</Table.HeaderCell>
                </Table.Row>
              </Table.Head>
              <Table.Body>
                {runs.data.map((run) => (
                  <Table.Row key={run.id}>
                    <Table.Cell>
                      <a href={hrefs.run(run.id)}>#{run.id}</a>
                    </Table.Cell>
                    <Table.Cell>{run.selection}</Table.Cell>
                    <Table.Cell>
                      <Tag data-color={runText[run.status].color}>{runText[run.status].label}</Tag>
                    </Table.Cell>
                    <Table.Cell className='lab-number'>
                      {formatDateTime(run.startedAt ?? run.createdAt)}
                    </Table.Cell>
                    <Table.Cell className='lab-number'>
                      {formatDuration(run.startedAt, run.finishedAt)}
                    </Table.Cell>
                    <Table.Cell className='lab-number'>{formatNumber(run.total)}</Table.Cell>
                    <Table.Cell className='lab-number'>
                      {formatNumber(run.counts.passed)}
                    </Table.Cell>
                    <Table.Cell className='lab-number'>
                      {formatNumber(run.counts.failed)}
                    </Table.Cell>
                    <Table.Cell className='lab-number'>
                      {formatNumber(run.counts.skipped)}
                    </Table.Cell>
                  </Table.Row>
                ))}
              </Table.Body>
            </Table>
          </div>
        )}
      </Section>
    </>
  );
}
