import { useTranslation } from 'react-i18next';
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
import classes from './PublishedAppsChart.module.css';

ChartJS.register(LinearScale, LineElement, PointElement, TimeScale, Tooltip);

const LINE_COLOR = '#0860a3';

export type PublishedAppsChartProps = {
  history: PublishedAppsDay[];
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
          title: (items) =>
            items.length
              ? new Date(items[0].parsed.x).toLocaleDateString('nb-NO', {
                  day: 'numeric',
                  month: 'long',
                  year: 'numeric',
                })
              : '',
          label: (item) => t('admin.platform.chart.tooltip_apps', { count: item.parsed.y }),
          afterLabel: (item) => {
            const day = history[item.dataIndex];
            return [
              t('admin.platform.chart.tooltip_added', { count: day.addedCount }),
              t('admin.platform.chart.tooltip_removed', { count: day.removedCount }),
            ];
          },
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
          callback: (value) => new Intl.NumberFormat('nb').format(Number(value)),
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
      <Line options={options} data={data} aria-label={t('admin.platform.chart.label')} role='img' />
    </div>
  );
};
