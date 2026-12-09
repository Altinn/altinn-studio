import {
  Button,
  Chip,
  Pagination,
  Paragraph,
  Search,
  Table,
  Tag,
  usePagination,
} from '@digdir/designsystemet-react';
import { useState } from 'react';

import type { AppHealth, AppStanding } from '../../domain/health.ts';
import { matchesSearch } from '../../domain/selection.ts';
import { hrefs } from '../route.ts';
import type { StartRun } from '../start-run.ts';
import { formatNumber, healthText, pluralApps } from '../texts.ts';
import { Cause, pagesPassed } from './Cause.tsx';
import { Section } from './Layout.tsx';

const PAGE_SIZE = 25;

type Filter = 'all' | AppHealth;

const filters: { value: Filter; label: string }[] = [
  { value: 'all', label: 'Alle' },
  { value: 'failed', label: 'Feilet' },
  { value: 'flaky', label: 'Ustabile' },
  { value: 'passed', label: 'Bestått' },
  { value: 'untested', label: 'Ikke testet' },
  { value: 'not-runnable', label: 'Kan ikke kjøres her' },
];

const matchesFilter = (standing: AppStanding, filter: Filter) =>
  filter === 'all' || standing.health === filter;

function AppRow({ standing, startRun }: { standing: AppStanding; startRun: StartRun }) {
  const { app, health, latest } = standing;
  const status = healthText[health];
  return (
    <Table.Row>
      <Table.Cell>
        <a href={hrefs.app(app.id)}>{app.id}</a>
      </Table.Cell>
      <Table.Cell>
        <Tag data-color={status.color}>{status.label}</Tag>
      </Table.Cell>
      <Table.Cell className='lab-number'>{pagesPassed(latest)}</Table.Cell>
      <Table.Cell>
        <Cause result={latest} fallback={app.notRunnableReason} />
      </Table.Cell>
      <Table.Cell>
        {app.runnable && (
          <Button
            variant='tertiary'
            data-size='sm'
            disabled={startRun.starting}
            aria-label={`Kjør ${app.id} på nytt`}
            onClick={() => startRun.start({ kind: 'app', id: app.id })}
          >
            Kjør på nytt
          </Button>
        )}
      </Table.Cell>
    </Table.Row>
  );
}

function Pages({
  current,
  total,
  onChange,
}: {
  current: number;
  total: number;
  onChange: (page: number) => void;
}) {
  const { pages, prevButtonProps, nextButtonProps } = usePagination({
    currentPage: current,
    totalPages: total,
    setCurrentPage: onChange,
  });
  return (
    <Pagination aria-label='Bla i appene' data-size='sm'>
      <Pagination.List>
        <Pagination.Item>
          <Pagination.Button {...prevButtonProps}>Forrige</Pagination.Button>
        </Pagination.Item>
        {pages.map(({ page, itemKey, buttonProps }) => (
          <Pagination.Item key={itemKey}>
            {typeof page === 'number' && (
              <Pagination.Button {...buttonProps} aria-label={`Side ${page}`}>
                {page}
              </Pagination.Button>
            )}
          </Pagination.Item>
        ))}
        <Pagination.Item>
          <Pagination.Button {...nextButtonProps}>Neste</Pagination.Button>
        </Pagination.Item>
      </Pagination.List>
    </Pagination>
  );
}

/** Every app with how it stands, to search, filter and run again. */
export function AppTable({
  standings,
  startRun,
}: {
  standings: AppStanding[];
  startRun: StartRun;
}) {
  const [query, setQuery] = useState('');
  const [filter, setFilter] = useState<Filter>('all');
  const [page, setPage] = useState(1);
  const found = standings.filter((standing) => matchesSearch(standing.app, query));
  const shown = found.filter((standing) => matchesFilter(standing, filter));
  const pageCount = Math.max(1, Math.ceil(shown.length / PAGE_SIZE));
  const currentPage = Math.min(page, pageCount);
  const onPage = shown.slice((currentPage - 1) * PAGE_SIZE, currentPage * PAGE_SIZE);
  const changeQuery = (value: string) => {
    setQuery(value);
    setPage(1);
  };

  return (
    <Section
      id='apper-tittel'
      title='Apper'
      aside={
        <div className='lab-row'>
          {query.trim() && found.length > 0 && (
            <Button
              variant='secondary'
              data-size='sm'
              disabled={startRun.starting}
              onClick={() => startRun.start({ kind: 'search', query })}
            >
              Kjør de {formatNumber(found.length)} treffene
            </Button>
          )}
          <div className='lab-search'>
            <Search>
              <Search.Input
                aria-label='Søk etter app'
                placeholder='Søk etter app …'
                value={query}
                onChange={(event) => changeQuery(event.target.value)}
              />
              <Search.Clear onClick={() => changeQuery('')} />
            </Search>
          </div>
        </div>
      }
    >
      <div role='group' aria-label='Filtrer på status' className='lab-row'>
        {filters.map((option) => (
          <Chip.Radio
            key={option.value}
            name='status'
            value={option.value}
            checked={filter === option.value}
            onChange={() => {
              setFilter(option.value);
              setPage(1);
            }}
          >
            {option.label}{' '}
            {formatNumber(found.filter((standing) => matchesFilter(standing, option.value)).length)}
          </Chip.Radio>
        ))}
      </div>
      <div className='lab-scroll'>
        <Table data-size='sm' hover className='lab-table'>
          <Table.Head>
            <Table.Row>
              <Table.HeaderCell>App</Table.HeaderCell>
              <Table.HeaderCell>Status</Table.HeaderCell>
              <Table.HeaderCell>Sider uten feil</Table.HeaderCell>
              <Table.HeaderCell>Årsak</Table.HeaderCell>
              <Table.HeaderCell>Handling</Table.HeaderCell>
            </Table.Row>
          </Table.Head>
          <Table.Body>
            {onPage.map((standing) => (
              <AppRow key={standing.app.id} standing={standing} startRun={startRun} />
            ))}
          </Table.Body>
        </Table>
      </div>
      <div className='lab-row lab-row--spread'>
        <Paragraph data-size='sm' className='lab-subtle'>
          Viser {formatNumber(onPage.length)} av {pluralApps(shown.length)}
        </Paragraph>
        {pageCount > 1 && <Pages current={currentPage} total={pageCount} onChange={setPage} />}
      </div>
    </Section>
  );
}
