import type { ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { EnvTextConfigField } from '../../EnvironmentConfig';
import { useCorrespondenceResource } from './useCorrespondenceResource';

export type EditCorrespondenceResourceProps = {
  isUserControlledSigningTask: boolean;
};

/**
 * User-controlled signing needs the resource to notify signees. On other signing tasks it only
 * sends a receipt, so the texts differ.
 */
export const EditCorrespondenceResource = ({
  isUserControlledSigningTask,
}: EditCorrespondenceResourceProps): ReactElement => {
  const { t } = useTranslation();
  const { entries, updateEntries } = useCorrespondenceResource();

  const label = isUserControlledSigningTask
    ? t('process_editor.configuration_panel.correspondence_resource')
    : t('process_editor.configuration_panel.correspondence_resource_receipt');
  const description = isUserControlledSigningTask
    ? t('process_editor.configuration_panel.correspondence_resource_description')
    : t('process_editor.configuration_panel.correspondence_resource_receipt_description');

  return (
    <EnvTextConfigField
      description={description}
      entries={entries}
      label={label}
      onChange={updateEntries}
    />
  );
};
