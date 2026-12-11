import { useTranslation } from 'react-i18next';
import type { PublishedAppsSummary as Summary } from 'admin/features/platform/utils/publishedApps';
import {
  formatChange,
  formatDay,
  formatNumber,
  MONTHS_PER_YEAR,
} from 'admin/features/platform/utils/publishedApps';
import classes from './PublishedAppsSummary.module.css';

type PublishedAppsSummaryProps = {
  summary: Summary;
  months: number;
  periodStart: string | null;
  /** False when the counts start inside the period, so the numbers are from `periodStart` only. */
  coversPeriod: boolean;
};

/** The environment as a whole, before the table per service owner. */
export const PublishedAppsSummary = ({
  summary,
  months,
  periodStart,
  coversPeriod,
}: PublishedAppsSummaryProps) => {
  const { t } = useTranslation();
  const period = (): string => {
    if (!coversPeriod && periodStart !== null) {
      return t('admin.platform.summary.period_since', { date: formatDay(periodStart) });
    }
    return months > MONTHS_PER_YEAR
      ? t('admin.platform.summary.period_years', { count: months / MONTHS_PER_YEAR })
      : t('admin.platform.summary.period_months', { count: months });
  };
  const tiles = [
    {
      label: t('admin.platform.summary.service_owners'),
      value: formatNumber(summary.serviceOwnersWithApps),
      detail: t('admin.platform.summary.service_owners_detail'),
    },
    {
      label: t('admin.platform.summary.apps'),
      value: formatNumber(summary.appCount),
      detail:
        summary.change === null || periodStart === null
          ? t('admin.platform.summary.apps_change_none')
          : t('admin.platform.summary.apps_change', {
              change: formatChange(summary.change),
              period: period(),
            }),
    },
    {
      label: t('admin.platform.summary.added', { period: period() }),
      value: formatNumber(summary.addedCount),
      detail: t('admin.platform.summary.removed', {
        formatted: formatNumber(summary.removedCount),
      }),
    },
  ];
  return (
    <dl className={classes.summary}>
      {tiles.map((tile) => (
        <div key={tile.label} className={classes.tile}>
          <dt className={classes.label}>{tile.label}</dt>
          <dd className={classes.value}>{tile.value}</dd>
          <dd className={classes.detail}>{tile.detail}</dd>
        </div>
      ))}
    </dl>
  );
};
