import { Alert, Button, Card, Heading, Paragraph } from '@digdir/designsystemet-react';

import { type AppStanding, type HealthCounts, failuresByCategory } from '../../domain/health.ts';
import { type Overview, api } from '../api.ts';
import { AppTable } from '../components/AppTable.tsx';
import { Loading, PageTitle } from '../components/Layout.tsx';
import { OrgTable } from '../components/OrgTable.tsx';
import { ResultBar } from '../components/ResultBar.tsx';
import { RunProgress } from '../components/RunProgress.tsx';
import { useLive } from '../live.ts';
import { hrefs } from '../route.ts';
import { useStartRun } from '../start-run.ts';
import { categoryText, formatDateTime, formatNumber, pluralApps } from '../texts.ts';

function subtitleOf(overview: Overview): string {
  const catalog = `${pluralApps(overview.apps)} fra ${overview.orgs} tjenesteeiere`;
  const { lastRun } = overview;
  return lastRun
    ? `${catalog} · kjøring #${lastRun.id} ble ferdig ${formatDateTime(lastRun.finishedAt)} · localtest`
    : `${catalog} · ingen kjøringer ennå`;
}

function kpisOf(counts: HealthCounts, apps: number) {
  const tested = counts.passed + counts.failed + counts.flaky;
  return [
    {
      label: 'Apper testet',
      value: tested,
      note: `av ${formatNumber(apps - counts['not-runnable'])} som kan kjøres her`,
    },
    { label: 'Bestått', value: counts.passed, note: 'Bestod hver gang i de siste testene' },
    { label: 'Feilet', value: counts.failed, note: 'Feilet hver gang i de siste testene' },
    {
      label: 'Ustabile',
      value: counts.flaky,
      note: 'Både bestått og feilet i de tre siste testene',
    },
    {
      label: 'Kan ikke kjøres her',
      value: counts['not-runnable'],
      note: '.NET-versjonen mangler, eller Altinn.App er for gammel',
    },
  ];
}

function Kpis({ overview }: { overview: Overview }) {
  return (
    <div className='lab-cards'>
      {kpisOf(overview.counts, overview.apps).map((kpi) => (
        <Card key={kpi.label} data-color='neutral'>
          <Paragraph data-size='sm' className='lab-subtle'>
            {kpi.label}
          </Paragraph>
          <Paragraph data-size='xl' className='lab-number'>
            <strong>{formatNumber(kpi.value)}</strong>
          </Paragraph>
          <Paragraph data-size='xs' className='lab-subtle'>
            {kpi.note}
          </Paragraph>
        </Card>
      ))}
    </div>
  );
}

function FailureCauses({ standings }: { standings: AppStanding[] }) {
  const causes = failuresByCategory(standings);
  const most = causes[0]?.apps ?? 0;
  return (
    <Card data-color='neutral'>
      <div className='lab-stack'>
        <Heading level={2} data-size='xs'>
          Hvorfor feilet det?
        </Heading>
        {causes.length === 0 && (
          <Paragraph className='lab-subtle'>Ingen apper feiler nå.</Paragraph>
        )}
        {causes.map(({ category, apps }) => (
          <div key={category} className='lab-stack'>
            <div className='lab-row lab-row--spread'>
              <Paragraph data-size='sm'>{categoryText[category]}</Paragraph>
              <Paragraph data-size='sm' className='lab-number'>
                <strong>{pluralApps(apps)}</strong>
              </Paragraph>
            </div>
            <div aria-hidden='true' className='lab-progress'>
              <div
                className='lab-progress__done lab-failed'
                style={{ width: `${(apps / most) * 100}%` }}
              />
            </div>
          </div>
        ))}
      </div>
    </Card>
  );
}

export function OverviewPage() {
  const overview = useLive(api.overview, []);
  const standings = useLive(api.apps, []);
  const startRun = useStartRun();
  if (!overview.data || !standings.data) {
    return <Loading error={overview.error ?? standings.error} />;
  }
  const { counts, apps, activeRun, lastRun, environmentUp, byOrg } = overview.data;
  const runnable = apps - counts['not-runnable'];
  return (
    <>
      <PageTitle
        title='Oversikt'
        subtitle={subtitleOf(overview.data)}
        actions={
          <>
            <Button
              variant='secondary'
              disabled={counts.failed === 0 || startRun.starting}
              onClick={() => startRun.start({ kind: 'failed' })}
            >
              Kjør bare de {formatNumber(counts.failed)} som feilet
            </Button>
            <Button disabled={startRun.starting} onClick={() => startRun.start({ kind: 'all' })}>
              Kjør alle {formatNumber(runnable)} apper
            </Button>
          </>
        }
      />
      {!environmentUp && (
        <Alert data-color='warning'>
          <Heading level={2} data-size='2xs'>
            localtest kjører ikke
          </Heading>
          <Paragraph>
            Start det med <code>studioctl env up</code> før du starter en kjøring.
          </Paragraph>
        </Alert>
      )}
      {startRun.error && <Alert data-color='danger'>{startRun.error}</Alert>}
      {activeRun && <RunProgress run={activeRun} linkToRun />}
      <Kpis overview={overview.data} />
      <div className='lab-columns'>
        <FailureCauses standings={standings.data} />
        {lastRun && (
          <Card data-color='neutral'>
            <div className='lab-stack'>
              <Heading level={2} data-size='xs'>
                Resultat for <a href={hrefs.run(lastRun.id)}>kjøring #{lastRun.id}</a>
              </Heading>
              <Paragraph data-size='sm' className='lab-subtle'>
                {lastRun.selection} · {pluralApps(lastRun.total)}
              </Paragraph>
              <ResultBar counts={lastRun.counts} />
            </div>
          </Card>
        )}
      </div>
      <OrgTable orgs={byOrg} startRun={startRun} />
      <AppTable standings={standings.data} startRun={startRun} />
    </>
  );
}
