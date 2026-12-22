import type { ChangeEvent, ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import classes from './SetupTabInputFields.module.css';
import type { ApplicationMetadata } from 'app-shared/types/ApplicationMetadata';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useAppMetadataMutation } from 'app-development/hooks/mutations';
import { useAppVersionQuery } from 'app-shared/hooks/queries';
import { isShowFullNationalIdentityNumberSupportedVersion } from 'app-development/utils/versionUtils';
import { StudioCard, StudioSwitch } from '@designer/components';
import { onEntryShowKey, updateOnEntryShow } from './utils';

export type SetupTabInputFieldsProps = {
  appMetadata: ApplicationMetadata;
};

export function SetupTabInputFields({ appMetadata }: SetupTabInputFieldsProps): ReactElement {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();

  const { mutate: updateAppMetadataMutation } = useAppMetadataMutation(org, app);
  const { data: appVersion } = useAppVersionQuery(org, app);

  const handleSaveAutoDeleteOnProcessEnd = (e: ChangeEvent<HTMLInputElement>) => {
    updateAppMetadataMutation({
      ...appMetadata,
      autoDeleteOnProcessEnd: e.target.checked,
    });
  };

  const handleSaveHideSettings = (e: ChangeEvent<HTMLInputElement>) => {
    updateAppMetadataMutation({
      ...appMetadata,
      messageBoxConfig: {
        ...appMetadata.messageBoxConfig,
        hideSettings: {
          ...appMetadata.messageBoxConfig?.hideSettings,
          hideAlways: e.target.checked,
        },
      },
    });
  };

  const handleSaveEnabled = (e: ChangeEvent<HTMLInputElement>) => {
    updateAppMetadataMutation({
      ...appMetadata,
      copyInstanceSettings: {
        ...appMetadata.copyInstanceSettings,
        enabled: e.target.checked,
      },
    });
  };

  const handleSaveShow = (e: ChangeEvent<HTMLInputElement>) => {
    const updatedMetadata = updateOnEntryShow(appMetadata, e.target.checked);
    updateAppMetadataMutation(updatedMetadata);
  };

  const handleSaveShowFullNationalIdentityNumber = (e: ChangeEvent<HTMLInputElement>) => {
    updateAppMetadataMutation({
      ...appMetadata,
      showFullNationalIdentityNumber: e.target.checked,
    });
  };

  const renderConfigSwitch = (
    label: string,
    description: string,
    checked: boolean,
    onChange: (e: ChangeEvent<HTMLInputElement>) => void,
  ) => (
    <StudioCard className={classes.card}>
      <StudioSwitch
        label={label}
        description={description}
        className={classes.switch}
        checked={checked}
        onChange={onChange}
        position='end'
        data-size='md'
      />
    </StudioCard>
  );

  return (
    <>
      {renderConfigSwitch(
        t('app_settings.setup_tab_switch_autoDeleteOnProcessEnd'),
        t('app_settings.setup_tab_switch_autoDeleteOnProcessEnd_description'),
        appMetadata?.autoDeleteOnProcessEnd,
        handleSaveAutoDeleteOnProcessEnd,
      )}
      {renderConfigSwitch(
        t('app_settings.setup_tab_switch_messageBoxConfig_hideSettings_hideAlways'),
        t('app_settings.setup_tab_switch_messageBoxConfig_hideSettings_hideAlways_description'),
        appMetadata?.messageBoxConfig?.hideSettings?.hideAlways,
        handleSaveHideSettings,
      )}
      {renderConfigSwitch(
        t('app_settings.setup_tab_switch_copyInstanceSettings_enabled'),
        t('app_settings.setup_tab_switch_copyInstanceSettings_enabled_description'),
        appMetadata?.copyInstanceSettings?.enabled,
        handleSaveEnabled,
      )}
      {renderConfigSwitch(
        t('app_settings.setup_tab_switch_onEntry_show'),
        t('app_settings.setup_tab_switch_onEntry_show_description'),
        appMetadata?.onEntry?.show === onEntryShowKey,
        handleSaveShow,
      )}
      {isShowFullNationalIdentityNumberSupportedVersion(appVersion?.backendVersion) &&
        renderConfigSwitch(
          t('app_settings.setup_tab_switch_showFullNationalIdentityNumber'),
          t('app_settings.setup_tab_switch_showFullNationalIdentityNumber_description'),
          appMetadata.showFullNationalIdentityNumber ?? false,
          handleSaveShowFullNationalIdentityNumber,
        )}
    </>
  );
}
