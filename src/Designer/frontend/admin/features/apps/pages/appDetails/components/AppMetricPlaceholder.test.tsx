import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { AppMetricPlaceholder } from './AppMetricPlaceholder';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { AppMetric } from 'admin/features/apps/types/metrics/AppMetric';

vi.mock('react-chartjs-2');

const metricName = 'altinn_app_lib_processes_started';

const defaultMetric: AppMetric = {
  name: metricName,
  timestamps: [],
  counts: [],
  bucketSize: 5,
  logsUrl: '',
};

const monitoringDocsUrl = 'https://docs.altinn.studio/nb/altinn-studio/v8/monitoring/';

const defaultProps = {
  range: 5,
  metric: defaultMetric,
  monitoringDocsUrl,
};

describe('AppMetricPlaceholder', () => {
  it('renders the metric title', () => {
    renderAppMetricPlaceholder();

    expect(screen.getByText(textMock(`admin.metrics.${metricName}`))).toBeInTheDocument();
  });

  it('renders a zero count', () => {
    renderAppMetricPlaceholder();

    expect(screen.getByText('0')).toBeInTheDocument();
  });

  it('renders the no data disclaimer text', () => {
    renderAppMetricPlaceholder();

    expect(screen.getByText(textMock('admin.metrics.app.no_data'))).toBeInTheDocument();
  });

  it('renders a link to the given monitoring docs', () => {
    renderAppMetricPlaceholder();

    const link = screen.getByRole('link', {
      name: textMock('admin.metrics.app.no_data_link'),
    });

    expect(link).toHaveAttribute('href', monitoringDocsUrl);
    expect(link).toHaveAttribute('target', '_blank');
  });
});

const renderAppMetricPlaceholder = (props: Partial<typeof defaultProps> = {}) => {
  render(<AppMetricPlaceholder {...defaultProps} {...props} />);
};
