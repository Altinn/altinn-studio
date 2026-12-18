import type { ReactElement } from 'react';
import classes from './AccessControlTab.module.css';
import { useTranslation } from 'react-i18next';
import { TabPageWrapper } from '../../TabPageWrapper';
import { TabPageHeader } from '../../TabPageHeader';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useAppMetadataQuery } from 'app-shared/hooks/queries';
import { LoadingTabData } from '../../LoadingTabData';
import { TabDataError } from '../../TabDataError';
import { StudioLink, StudioParagraph, StudioValidationMessage } from '@designer/components';
import { SelectAllowedPartyTypes } from './SelectAllowedPartyTypes';
import { useAppDocsUrl } from 'app-development/hooks/useAppDocsUrl';

export function AccessControlTab(): ReactElement {
  const { t } = useTranslation();
  return (
    <TabPageWrapper>
      <TabPageHeader text={t('app_settings.access_control_tab_heading')} />
      <AccessControlTabContent />
    </TabPageWrapper>
  );
}

function AccessControlTabContent(): ReactElement {
  const { org, app } = useStudioEnvironmentParams();
  const {
    data: appMetadata,
    status: appMetadataStatus,
    error: appMetadataError,
  } = useAppMetadataQuery(org, app);

  switch (appMetadataStatus) {
    case 'pending': {
      return <LoadingTabData />;
    }
    case 'error': {
      return (
        <TabDataError>
          {appMetadataError && (
            <StudioValidationMessage>{appMetadataError.message}</StudioValidationMessage>
          )}
        </TabDataError>
      );
    }
    case 'success': {
      return (
        <>
          <SelectAllowedPartyTypes appMetadata={appMetadata} />
          <AccessControlDocumentation />
        </>
      );
    }
  }
}

function AccessControlDocumentation(): ReactElement {
  const { t } = useTranslation();
  const docsUrl = useAppDocsUrl({
    v8: 'altinn-studio/v8/reference/logic/instantiation/',
    v9: 'altinn-studio/v9/develop-a-service/reference/configuration/instantiation-validation/',
  });

  return (
    <div>
      <StudioParagraph className={classes.docsLinkText}>
        {t('app_settings.access_control_tab_option_access_control_docs_link_text')}
      </StudioParagraph>
      <StudioLink href={docsUrl} target='_blank' rel='noopener noreferrer'>
        {t('app_settings.access_control_tab_option_access_control_docs_link')}
      </StudioLink>
    </div>
  );
}
