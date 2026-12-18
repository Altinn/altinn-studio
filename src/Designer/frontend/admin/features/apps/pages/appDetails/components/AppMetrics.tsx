import { useEnvironmentTitle } from 'admin/features/apps/hooks/useEnvironmentTitle';
import classes from './AppMetrics.module.css';
import {
  StudioAlert,
  StudioCard,
  StudioError,
  StudioHeading,
  StudioSpinner,
} from '@designer/components';
import { useAppMetricsQuery } from 'admin/features/apps/hooks/queries/useAppMetricsQuery';
import { useTranslation } from 'react-i18next';
import 'chartjs-adapter-date-fns';

import { AppMetric } from './AppMetric';
import { AppMetricPlaceholder } from './AppMetricPlaceholder';
import { useAppHealthMetricsQuery } from 'admin/features/apps/hooks/queries/useAppHealthMetricsQuery';
import { AppHealthMetric } from './AppHealthMetric';
import { TimeRangeSelect } from 'admin/features/apps/components/TimeRangeSelect/TimeRangeSelect';
import {
  Chart as ChartJS,
  LinearScale,
  BarElement,
  ArcElement,
  Title,
  Tooltip,
  Filler,
  TimeScale,
} from 'chart.js';
import { useAppErrorMetricsQuery } from 'admin/features/apps/hooks/queries/useAppErrorMetricsQuery';
import { AppErrorMetric } from './AppErrorMetric';
import { isHttpError } from 'app-shared/utils/networking';
import { useCurrentOrg } from 'admin/contexts/OrgContext';
import { useRequiredRoutePathsParams } from 'admin/hooks/useRequiredRoutePathsParams';
import { useAppMetadataQuery } from 'admin/features/apps/hooks/queries/useAppMetadataQuery';
import { isAtLeastV9 } from 'admin/features/apps/utils/appLibVersion';
import { altinnDocsUrl } from 'app-shared/ext-urls';

ChartJS.register(LinearScale, BarElement, ArcElement, Title, Tooltip, Filler, TimeScale);

export type AppMetricsProps = {
  range: number;
  setRange: (value: number) => void;
};

export const AppMetrics = ({ range, setRange }: AppMetricsProps) => {
  const {
    owner: org,
    environment,
    app,
  } = useRequiredRoutePathsParams(['owner', 'environment', 'app']);
  const { t } = useTranslation();

  const envTitle = useEnvironmentTitle(environment);
  const currentOrg = useCurrentOrg();
  const orgName = currentOrg.full_name || currentOrg.username;

  const {
    data: appHealthMetrics,
    isPending: appHealthMetricsIsPending,
    error: appHealthMetricsError,
    isError: appHealthMetricsIsError,
  } = useAppHealthMetricsQuery(org, environment, app, {
    hideDefaultError: true,
  });

  const {
    data: appErrorMetrics,
    isPending: appErrorMetricsIsPending,
    error: appErrorMetricsError,
    isError: appErrorMetricsIsError,
  } = useAppErrorMetricsQuery(org, environment, app, range!, {
    hideDefaultError: true,
  });

  const {
    data: appMetrics,
    isPending: appMetricsIsPending,
    error: appMetricsError,
    isError: appMetricsIsError,
  } = useAppMetricsQuery(org, environment, app, range!, {
    hideDefaultError: true,
  });

  const { data: appMetadata } = useAppMetadataQuery(org, environment, app);
  const appLibVersion = appMetadata?.altinnNugetVersion;
  const isV9 = !!appLibVersion && isAtLeastV9(appLibVersion);
  const monitoringDocsUrl = altinnDocsUrl({
    relativeUrl: isV9
      ? 'altinn-studio/v9/manage-a-service/monitor-and-instrument/'
      : 'altinn-studio/v8/guides/administration/monitor-and-instrument/',
  });

  const renderAppHealthMetrics = () => {
    if (appHealthMetricsIsPending) {
      return <StudioSpinner aria-label={t('admin.metrics.app.health.loading')} />;
    }

    if (appHealthMetricsIsError) {
      if (isHttpError(appHealthMetricsError) && appHealthMetricsError.response?.status === 403) {
        return (
          <StudioAlert data-color='info' className={classes.metric}>
            {t('admin.metrics.app.health.missing_rights', {
              envTitle,
              orgName,
            })}
          </StudioAlert>
        );
      } else {
        return (
          <StudioError className={classes.metric}>
            {t('admin.metrics.app.health.error')}
          </StudioError>
        );
      }
    }

    return appHealthMetrics?.map((metric) => <AppHealthMetric key={metric.name} metric={metric} />);
  };

  const renderAppErrorMetrics = () => {
    if (appErrorMetricsIsPending) {
      return <StudioSpinner aria-label={t('admin.metrics.app.errors.loading')} />;
    }

    if (appErrorMetricsIsError) {
      if (isHttpError(appErrorMetricsError) && appErrorMetricsError.response?.status === 403) {
        return (
          <StudioAlert data-color='info' className={classes.metric}>
            {t('admin.metrics.app.errors.missing_rights', {
              envTitle,
              orgName,
            })}
          </StudioAlert>
        );
      } else {
        return (
          <StudioError className={classes.metric}>
            {t('admin.metrics.app.errors.error')}
          </StudioError>
        );
      }
    }

    return appErrorMetrics?.map((metric) => (
      <AppErrorMetric key={metric.name} metric={metric} range={range} />
    ));
  };

  const renderAppMetrics = () => {
    if (appMetricsIsPending) {
      return <StudioSpinner aria-label={t('admin.metrics.app.loading')} />;
    }

    if (appMetricsIsError) {
      if (isHttpError(appMetricsError) && appMetricsError.response?.status === 403) {
        return (
          <StudioAlert data-color='info' className={classes.metric}>
            {t('admin.metrics.app.missing_rights', { envTitle, orgName })}
          </StudioAlert>
        );
      } else {
        return <StudioError className={classes.metric}>{t('admin.metrics.app.error')}</StudioError>;
      }
    }

    const hasData = appMetrics?.some((metric) => metric.counts.length > 0);
    if (!hasData) {
      return appMetrics?.map((metric) => (
        <AppMetricPlaceholder
          key={metric.name}
          metric={metric}
          range={range}
          monitoringDocsUrl={monitoringDocsUrl}
        />
      ));
    }

    return appMetrics?.map((metric) => (
      <AppMetric key={metric.name} metric={metric} range={range} />
    ));
  };

  return (
    <StudioCard data-color='neutral' className={classes.container}>
      <StudioHeading className={classes.heading} data-size='sm'>
        <TimeRangeSelect
          label={t('admin.metrics.heading')}
          value={range!}
          onChange={(e) => setRange(e)}
        />
      </StudioHeading>
      <div className={classes.content}>
        {renderAppHealthMetrics()}
        {renderAppErrorMetrics()}
        {renderAppMetrics()}
      </div>
    </StudioCard>
  );
};
