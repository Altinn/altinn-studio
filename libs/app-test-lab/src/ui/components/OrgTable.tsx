import { Button, Paragraph, Table } from '@digdir/designsystemet-react';
import { useState } from 'react';

import type { OrgStanding } from '../../domain/health.ts';
import type { StartRun } from '../start-run.ts';
import { formatNumber } from '../texts.ts';
import { Section } from './Layout.tsx';

const FIRST_SHOWN = 8;

export function OrgTable({ orgs, startRun }: { orgs: OrgStanding[]; startRun: StartRun }) {
  const [showAll, setShowAll] = useState(false);
  const shown = showAll ? orgs : orgs.slice(0, FIRST_SHOWN);
  return (
    <Section
      id='eiere-tittel'
      title='Tjenesteeiere'
      description='Sortert etter antall apper som feilet.'
      aside={
        <Paragraph data-size='sm' className='lab-subtle'>
          Viser {shown.length} av {orgs.length}
        </Paragraph>
      }
    >
      <div className='lab-scroll'>
        <Table data-size='sm' hover className='lab-table'>
          <Table.Head>
            <Table.Row>
              <Table.HeaderCell>Tjenesteeier</Table.HeaderCell>
              <Table.HeaderCell>Apper</Table.HeaderCell>
              <Table.HeaderCell>Bestått</Table.HeaderCell>
              <Table.HeaderCell>Feilet</Table.HeaderCell>
              <Table.HeaderCell>Ustabile</Table.HeaderCell>
              <Table.HeaderCell>Kan ikke kjøres her</Table.HeaderCell>
              <Table.HeaderCell>Handling</Table.HeaderCell>
            </Table.Row>
          </Table.Head>
          <Table.Body>
            {shown.map(({ org, apps, counts }) => (
              <Table.Row key={org}>
                <Table.Cell>
                  <strong>{org}</strong>
                </Table.Cell>
                <Table.Cell className='lab-number'>{formatNumber(apps)}</Table.Cell>
                <Table.Cell className='lab-number'>{formatNumber(counts.passed)}</Table.Cell>
                <Table.Cell className='lab-number'>{formatNumber(counts.failed)}</Table.Cell>
                <Table.Cell className='lab-number'>{formatNumber(counts.flaky)}</Table.Cell>
                <Table.Cell className='lab-number'>
                  {formatNumber(counts['not-runnable'])}
                </Table.Cell>
                <Table.Cell>
                  <Button
                    variant='tertiary'
                    data-size='sm'
                    disabled={startRun.starting}
                    onClick={() => startRun.start({ kind: 'org', org })}
                  >
                    Kjør {org}
                  </Button>
                </Table.Cell>
              </Table.Row>
            ))}
          </Table.Body>
        </Table>
      </div>
      {orgs.length > FIRST_SHOWN && (
        <Button variant='tertiary' data-size='sm' onClick={() => setShowAll(!showAll)}>
          {showAll ? 'Vis færre' : `Vis alle ${orgs.length}`}
        </Button>
      )}
    </Section>
  );
}
