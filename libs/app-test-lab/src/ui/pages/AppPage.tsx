import { Alert, Button, Paragraph, Table, Tag } from '@digdir/designsystemet-react';

import type { SmokeReport } from '@altinn-studio/app-test';

import { type AppReport, api } from '../api.ts';
import { Cause, pagesPassed } from '../components/Cause.tsx';
import { Findings } from '../components/Findings.tsx';
import { Loading, PageTitle, Section } from '../components/Layout.tsx';
import { useLive } from '../live.ts';
import { hrefs } from '../route.ts';
import { useStartRun } from '../start-run.ts';
import { formatDateTime, healthText, resultText } from '../texts.ts';

const pageStatusText: Record<SmokeReport['pages'][number]['status'], string> = {
  checked: 'Sjekket',
  hidden: 'Skjult, ifølge orakelet',
  undecided: 'Orakelet kan ikke avgjøre',
};

/** The pages of the smoke report, with what the oracle could and could not decide on each. */
function ReportPages({ report }: { report: SmokeReport }) {
  return (
    <div className='lab-scroll'>
      <Table data-size='sm' className='lab-table'>
        <Table.Head>
          <Table.Row>
            <Table.HeaderCell>Side</Table.HeaderCell>
            <Table.HeaderCell>Status</Table.HeaderCell>
            <Table.HeaderCell>Komponenter sjekket</Table.HeaderCell>
            <Table.HeaderCell>Uavgjort</Table.HeaderCell>
            <Table.HeaderCell>Avvik</Table.HeaderCell>
          </Table.Row>
        </Table.Head>
        <Table.Body>
          {report.pages.map((page) => (
            <Table.Row key={page.page}>
              <Table.Cell>{page.page}</Table.Cell>
              <Table.Cell>{pageStatusText[page.status]}</Table.Cell>
              <Table.Cell className='lab-number'>{page.checked}</Table.Cell>
              <Table.Cell className='lab-number'>{page.undecided}</Table.Cell>
              <Table.Cell className='lab-number'>
                {page.mismatches.length + page.problems.length}
              </Table.Cell>
            </Table.Row>
          ))}
        </Table.Body>
      </Table>
    </div>
  );
}

function LatestResult({ report }: { report: AppReport }) {
  const { latest } = report.standing;
  const details = report.latestDetails;
  if (!latest) {
    return <Paragraph className='lab-subtle'>Appen er ikke testet ennå.</Paragraph>;
  }
  const smoke = details?.report;
  return (
    <div className='lab-stack'>
      <div className='lab-row'>
        <Tag data-color={resultText[latest.status].color}>{resultText[latest.status].label}</Tag>
        <Paragraph data-size='sm'>
          <a href={hrefs.run(latest.runId)}>Kjøring #{latest.runId}</a> ·{' '}
          {formatDateTime(latest.finishedAt)} · {pagesPassed(latest)}
          {smoke?.party && ` · testbruker ${smoke.party}`}
        </Paragraph>
      </div>
      {latest.status !== 'passed' && <Cause result={latest} />}
      {smoke && smoke.pages.length > 0 && <ReportPages report={smoke} />}
      <Findings findings={details?.findings ?? []} />
      {details?.detail && (
        <pre className='lab-log' aria-label='Utdata fra steget som feilet'>
          {details.detail}
        </pre>
      )}
    </div>
  );
}

function History({ history }: { history: AppReport['history'] }) {
  if (history.length === 0) {
    return <Paragraph className='lab-subtle'>Ingen kjøringer ennå.</Paragraph>;
  }
  return (
    <div className='lab-scroll'>
      <Table data-size='sm' className='lab-table'>
        <Table.Head>
          <Table.Row>
            <Table.HeaderCell>Kjøring</Table.HeaderCell>
            <Table.HeaderCell>Ferdig</Table.HeaderCell>
            <Table.HeaderCell>Status</Table.HeaderCell>
            <Table.HeaderCell>Sider uten feil</Table.HeaderCell>
            <Table.HeaderCell>Årsak</Table.HeaderCell>
          </Table.Row>
        </Table.Head>
        <Table.Body>
          {history.map((result) => (
            <Table.Row key={result.id}>
              <Table.Cell>
                <a href={hrefs.run(result.runId)}>#{result.runId}</a>
              </Table.Cell>
              <Table.Cell className='lab-number'>{formatDateTime(result.finishedAt)}</Table.Cell>
              <Table.Cell>
                <Tag data-color={resultText[result.status].color}>
                  {resultText[result.status].label}
                </Tag>
              </Table.Cell>
              <Table.Cell className='lab-number'>{pagesPassed(result)}</Table.Cell>
              <Table.Cell>
                <Cause result={result} />
              </Table.Cell>
            </Table.Row>
          ))}
        </Table.Body>
      </Table>
    </div>
  );
}

export function AppPage({ appId }: { appId: string }) {
  const report = useLive(() => api.app(appId), [appId]);
  const startRun = useStartRun();
  if (!report.data) {
    return <Loading error={report.error} />;
  }
  const { app, health } = report.data.standing;
  const frameworks = [
    app.altinnAppVersion && `Altinn.App v${app.altinnAppVersion}`,
    app.targetFramework,
    app.dir,
  ].filter(Boolean);
  return (
    <>
      <PageTitle
        title={app.id}
        subtitle={frameworks.join(' · ')}
        actions={
          <>
            <Tag data-color={healthText[health].color}>{healthText[health].label}</Tag>
            {app.runnable && (
              <Button
                disabled={startRun.starting}
                onClick={() => startRun.start({ kind: 'app', id: app.id })}
              >
                Kjør på nytt
              </Button>
            )}
          </>
        }
      />
      {startRun.error && <Alert data-color='danger'>{startRun.error}</Alert>}
      {!app.runnable && (
        <Alert data-color='info'>Kan ikke kjøres her: {app.notRunnableReason}</Alert>
      )}
      <Section id='siste-tittel' title='Siste resultat'>
        <LatestResult report={report.data} />
      </Section>
      <Section id='historikk-tittel' title='Historikk'>
        <History history={report.data.history} />
      </Section>
    </>
  );
}
