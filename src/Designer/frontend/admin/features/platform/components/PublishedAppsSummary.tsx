import { useTranslation } from 'react-i18next';
import type { PublishedAppsSummary as Summary } from 'admin/features/platform/utils/publishedApps';
import { formatChange } from 'admin/features/platform/utils/publishedApps';
import classes from './PublishedAppsSummary.module.css';

export type PublishedAppsSummaryProps = {
  summary: Summary;
  periodStart: string | null;
};

const formatNumber = (n: number): string => new Intl.NumberFormat('nb').format(n);

export const formatDay = (day: string): string =>
  new Date(day).toLocaleDateString('nb-NO', { day: 'numeric', month: 'long', year: 'numeric' });

/** The environment as a whole, before the table per service owner. */
export const PublishedAppsSummary = ({ summary, periodStart }: PublishedAppsSummaryProps) => {
  const { t } = useTranslation();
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
              date: formatDay(periodStart),
            }),
    },
    {
      label: t('admin.platform.summary.added'),
      value: formatNumber(summary.addedCount),
      detail: t('admin.platform.summary.removed', { count: summary.removedCount }),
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
