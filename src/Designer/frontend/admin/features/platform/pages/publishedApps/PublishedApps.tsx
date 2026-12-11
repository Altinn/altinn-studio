import { useMemo, useState } from 'react';
import type { ChangeEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { isHttpError } from 'app-shared/utils/networking';
import {
  StudioAlert,
  StudioError,
  StudioHeading,
  StudioParagraph,
  StudioSearch,
  StudioSelect,
  StudioSpinner,
  StudioTableLocalPagination,
  StudioTabs,
} from '@designer/components';
import type { Columns } from '@designer/components';
import { useQueryParamState } from 'admin/features/apps/hooks/useQueryParamState';
import { usePlatformPublishedAppsQuery } from 'admin/features/platform/hooks/queries/usePlatformPublishedAppsQuery';
import { usePaginationTexts } from 'admin/features/platform/hooks/usePaginationTexts';
import { PublishedAppsChart } from 'admin/features/platform/components/PublishedAppsChart';
import { PublishedAppsSummary } from 'admin/features/platform/components/PublishedAppsSummary';
import type { PlatformPublishedApps } from 'admin/features/platform/types/PlatformPublishedApps';
import {
  formatChange,
  formatDay,
  MONTHS_PER_YEAR,
  publishedAppsSummary,
  serviceOwnerRows,
} from 'admin/features/platform/utils/publishedApps';
import classes from './PublishedApps.module.css';

/** The environments the nightly count covers. The other test environments hold only test apps. */
const PLATFORM_ENVIRONMENTS = ['production', 'tt02'];
/** The endpoint returns up to ten years, so longer periods can be added here when there is that much to show. */
const PERIOD_MONTHS = [1, 3, 6, 12, 24, 36];
const DEFAULT_PERIOD_MONTHS = 6;

/**
 * The platform view for the Studio team: how many apps every service owner has published in an
 * environment. Environment and period live in the query string, so a link carries them along.
 */
export const PublishedApps = () => {
  const { t } = useTranslation();
  const [environmentParam, setEnvironment] = useQueryParamState<string>(
    'environment',
    PLATFORM_ENVIRONMENTS[0],
  );
  const [monthsParam, setMonths] = useQueryParamState<number>('months', DEFAULT_PERIOD_MONTHS);
  const environment = PLATFORM_ENVIRONMENTS.includes(environmentParam)
    ? environmentParam
    : PLATFORM_ENVIRONMENTS[0];
  const months = PERIOD_MONTHS.includes(monthsParam) ? monthsParam : DEFAULT_PERIOD_MONTHS;
  const query = usePlatformPublishedAppsQuery(environment, months);

  return (
    <div className={classes.page}>
      <StudioHeading level={1} data-size='md'>
        {t('admin.platform.title')}
      </StudioHeading>
      <StudioTabs value={environment} onChange={setEnvironment}>
        <StudioTabs.List>
          {PLATFORM_ENVIRONMENTS.map((env) => (
            <StudioTabs.Tab key={env} value={env}>
              {t('admin.environment.name', { environment: env })}
            </StudioTabs.Tab>
          ))}
        </StudioTabs.List>
        {PLATFORM_ENVIRONMENTS.map((env) => (
          <StudioTabs.Panel key={env} value={env} className={classes.panel}>
            {env === environment && (
              <>
                {query.isPending && <StudioSpinner aria-label={t('admin.platform.loading')} />}
                {query.isError &&
                  (isHttpError(query.error) && query.error.response?.status === 403 ? (
                    <StudioAlert data-color='info'>
                      {t('admin.platform.missing_rights')}
                    </StudioAlert>
                  ) : (
                    <StudioError>{t('admin.platform.error')}</StudioError>
                  ))}
                {query.isSuccess && (
                  <PublishedAppsWithData
                    publishedApps={query.data}
                    months={months}
                    onMonthsChange={setMonths}
                  />
                )}
              </>
            )}
          </StudioTabs.Panel>
        ))}
      </StudioTabs>
    </div>
  );
};

type PublishedAppsWithDataProps = {
  publishedApps: PlatformPublishedApps;
  months: number;
  onMonthsChange: (months: number) => void;
};

const PublishedAppsWithData = ({
  publishedApps,
  months,
  onMonthsChange,
}: PublishedAppsWithDataProps) => {
  const { t } = useTranslation();
  const paginationTexts = usePaginationTexts();
  const [search, setSearch] = useState('');
  const rows = useMemo(() => serviceOwnerRows(publishedApps), [publishedApps]);
  const summary = useMemo(() => publishedAppsSummary(publishedApps), [publishedApps]);

  if (publishedApps.countedAt === null) {
    return <StudioAlert data-color='info'>{t('admin.platform.not_counted')}</StudioAlert>;
  }

  const staleOrgs = rows.filter((row) => row.staleSince !== null).map((row) => row.org);
  const needle = search.trim().toLowerCase();

  const columns: Columns = [
    {
      accessor: 'org',
      heading: t('admin.platform.service_owners.org'),
      sortable: true,
    },
    {
      accessor: 'appCount',
      heading: t('admin.platform.service_owners.apps'),
      sortable: true,
      headerCellClass: classes.numeric,
      bodyCellClass: classes.numeric,
    },
    {
      accessor: 'change',
      heading: t('admin.platform.service_owners.change'),
      sortable: true,
      headerCellClass: classes.numeric,
      bodyCellClass: classes.numeric,
      bodyCellFormatter: (change: number | null) => (change === null ? '–' : formatChange(change)),
    },
  ];

  const tableRows = rows
    .filter((row) => row.org.toLowerCase().includes(needle))
    .toSorted((a, b) => b.appCount - a.appCount || a.org.localeCompare(b.org))
    .map((row) => ({ id: row.org, ...row }));

  return (
    <div className={classes.content}>
      <StudioParagraph data-size='sm' className={classes.stamp}>
        {t('admin.platform.counted_at', {
          time: new Date(publishedApps.countedAt).toLocaleString('nb-NO', {
            dateStyle: 'long',
            timeStyle: 'short',
          }),
        })}
      </StudioParagraph>
      {staleOrgs.length > 0 && (
        <StudioAlert data-color='warning' data-size='sm'>
          {t('admin.platform.stale', { count: staleOrgs.length, orgs: staleOrgs.join(', ') })}
        </StudioAlert>
      )}
      <PublishedAppsSummary
        summary={summary}
        months={months}
        periodStart={publishedApps.periodStart}
        coversPeriod={publishedApps.coversPeriod}
      />
      <section className={classes.card}>
        <div className={classes.cardHeader}>
          <StudioHeading level={2} data-size='xs'>
            {t('admin.platform.chart.title')}
          </StudioHeading>
          <StudioSelect
            label={t('admin.platform.period')}
            value={months}
            onChange={(e: ChangeEvent<HTMLSelectElement>) => onMonthsChange(Number(e.target.value))}
            className={classes.select}
          >
            {PERIOD_MONTHS.map((option) => (
              <StudioSelect.Option key={option} value={option}>
                {option > MONTHS_PER_YEAR
                  ? t('admin.platform.period_years', { count: option / MONTHS_PER_YEAR })
                  : t('admin.platform.period_months', { count: option })}
              </StudioSelect.Option>
            ))}
          </StudioSelect>
        </div>
        <PublishedAppsChart history={publishedApps.history} />
        <StudioParagraph data-size='sm' className={classes.stamp}>
          {!publishedApps.coversPeriod &&
            publishedApps.periodStart !== null &&
            `${t('admin.platform.chart.since', { date: formatDay(publishedApps.periodStart) })} `}
          {t('admin.platform.chart.counted_nightly')}
        </StudioParagraph>
      </section>
      <StudioSearch
        className={classes.search}
        value={search}
        onChange={(e: ChangeEvent<HTMLInputElement>) => setSearch(e.target.value)}
        label={t('admin.platform.service_owners.search')}
      />
      <StudioTableLocalPagination
        columns={columns}
        rows={tableRows}
        size='small'
        emptyTableFallback={
          <StudioParagraph data-size='sm'>
            {t('admin.platform.service_owners.no_results')}
          </StudioParagraph>
        }
        pagination={{ pageSizeOptions: [25, 50, 100], paginationTexts }}
      />
    </div>
  );
};
