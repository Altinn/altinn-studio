import { StudioLink } from '@designer/components';
import { useTranslation } from 'react-i18next';
import { ShieldLockIcon } from '@designer/icons';
import { PackagesRouter } from 'app-shared/navigation/PackagesRouter';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { RoutePaths } from 'app-development/enums/RoutePaths';
import { typedLocalStorage } from '@designer/pure-functions';
import { LocalStorageKey } from 'app-shared/enums/LocalStorageKey';

export const PolicyEditorLink = () => {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();

  const packagesRouter = new PackagesRouter({ org, app });
  const settingsPageHref: string = packagesRouter.getPackageNavigationUrl(
    'appSettings',
    '?currentTab=policy',
  );

  const handleClick = () => {
    typedLocalStorage.setItem<RoutePaths>(
      LocalStorageKey.PreviousRouteBeforeSettings,
      RoutePaths.ProcessEditor,
    );
  };

  return (
    <StudioLink onClick={handleClick} href={settingsPageHref} icon={<ShieldLockIcon />}>
      {t('process_editor.configuration_panel.edit_policy_open_policy_editor_link')}
    </StudioLink>
  );
};
