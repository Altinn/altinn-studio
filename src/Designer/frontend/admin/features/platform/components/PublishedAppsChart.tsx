import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { Line } from 'react-chartjs-2';
import {
  Chart as ChartJS,
  LinearScale,
  LineElement,
  PointElement,
  TimeScale,
  Tooltip,
} from 'chart.js';
import type { ChartOptions } from 'chart.js';
import 'chartjs-adapter-date-fns';
import { nb } from 'date-fns/locale';
import type { PublishedAppsDay } from 'admin/features/platform/types/PlatformPublishedApps';
import { formatDay, formatNumber } from 'admin/features/platform/utils/publishedApps';
import classes from './PublishedAppsChart.module.css';

ChartJS.register(LinearScale, LineElement, PointElement, TimeScale, Tooltip);

const LINE_COLOR = '#0860a3';
/** More names than this make the tooltip taller than the chart, so the tooltip gives the number instead. */
const MAX_NAMED_SERVICE_OWNERS = 5;

type PublishedAppsChartProps = {
  history: PublishedAppsDay[];
};

// The count picks singular or plural, and the formatted number is what the text shows.
const tooltipText = (key: string, count: number, t: TFunction): string =>
  t(key, { count, formatted: formatNumber(count) });

/** The lines under the number of apps in the tooltip of a day. */
export const tooltipDetails = (day: PublishedAppsDay, t: TFunction): string[] => {
  const lines = [
    tooltipText('admin.platform.chart.tooltip_added', day.addedCount, t),
    tooltipText('admin.platform.chart.tooltip_removed', day.removedCount, t),
  ];
  if (day.notCounted.length > MAX_NAMED_SERVICE_OWNERS) {
    lines.push(
      t('admin.platform.chart.tooltip_not_counted_many', {
        formatted: formatNumber(day.notCounted.length),
      }),
    );
  } else if (day.notCounted.length > 0) {
    lines.push(t('admin.platform.chart.tooltip_not_counted', { orgs: day.notCounted.join(', ') }));
  }
  return lines;
};

// The values of the chart are only in the tooltip, which a screen reader cannot reach, so the label carries
// where the line starts and ends.
const chartLabel = (history: PublishedAppsDay[], t: TFunction): string => {
  const first = history.at(0);
  const last = history.at(-1);
  if (!first || !last) return t('admin.platform.chart.label');
  return t('admin.platform.chart.label_with_values', {
    startCount: formatNumber(first.appCount),
    startDate: formatDay(first.date),
    endCount: formatNumber(last.appCount),
    endDate: formatDay(last.date),
  });
};

/** The number of published apps in the environment, one point per counted day. */
export const PublishedAppsChart = ({ history }: PublishedAppsChartProps) => {
  const { t } = useTranslation();

  const options: ChartOptions<'line'> = {
    responsive: true,
    maintainAspectRatio: false,
    interaction: { mode: 'index', intersect: false },
    plugins: {
      legend: { display: false },
      tooltip: {
        callbacks: {
          title: (items) => (items.length ? formatDay(items[0].parsed.x) : ''),
          label: (item) => tooltipText('admin.platform.chart.tooltip_apps', item.parsed.y, t),
          afterLabel: (item) => tooltipDetails(history[item.dataIndex], t),
        },
      },
    },
    scales: {
      x: {
        type: 'time',
        adapters: { date: { locale: nb } },
        time: { minUnit: 'day', displayFormats: { day: 'd. MMM', month: 'MMM yyyy' } },
        ticks: { maxRotation: 0, autoSkip: true, maxTicksLimit: 8 },
        grid: { display: false },
      },
      y: {
        ticks: {
          precision: 0,
          callback: (value) => formatNumber(Number(value)),
        },
      },
    },
  };

  const data = {
    datasets: [
      {
        data: history.map((day) => ({ x: new Date(day.date).getTime(), y: day.appCount })),
        borderColor: LINE_COLOR,
        backgroundColor: LINE_COLOR,
        borderWidth: 2,
        pointRadius: history.length > 31 ? 0 : 3,
        pointHoverRadius: 5,
      },
    ],
  };

  return (
    <div className={classes.chart}>
      <Line options={options} data={data} aria-label={chartLabel(history, t)} role='img' />
    </div>
  );
};
