import React from 'react';
import classes from './Documentation.module.css';
import { ExternalLinkIcon } from '@designer/icons';
import { useTranslation } from 'react-i18next';
import { useAppDocsUrl } from 'app-development/hooks/useAppDocsUrl';
import { StudioLink, StudioHeading } from '@designer/components';

export const Documentation = (): React.ReactElement => {
  const { t } = useTranslation();
  const docsUrl = useAppDocsUrl({
    v8: 'altinn-studio/v8/getting-started/',
    v9: 'altinn-studio/v9/getting-started/',
  });
  return (
    <div className={classes.documentation}>
      <StudioHeading level={2} data-size='2xs'>
        {t('overview.documentation.title')}
      </StudioHeading>
      <StudioLink href={docsUrl} className={classes.link}>
        <span>{t('overview.documentation.link')}</span>
        <ExternalLinkIcon className={classes.linkIcon} />
      </StudioLink>
    </div>
  );
};
