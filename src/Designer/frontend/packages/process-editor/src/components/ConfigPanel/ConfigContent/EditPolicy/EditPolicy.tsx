import { StudioAlert, StudioRedirectBox } from '@designer/components';
import { useTranslation } from 'react-i18next';
import classes from './EditPolicy.module.css';
import { PolicyEditorLink } from './PolicyEditorLink';

export const EditPolicy = () => {
  const { t } = useTranslation();

  return (
    <div className={classes.configContent}>
      <StudioAlert>{t('process_editor.configuration_panel.edit_policy_alert_message')}</StudioAlert>
      <StudioRedirectBox
        title={t('process_editor.configuration_panel.edit_policy_open_policy_editor_heading')}
      >
        <PolicyEditorLink />
      </StudioRedirectBox>
    </div>
  );
};
