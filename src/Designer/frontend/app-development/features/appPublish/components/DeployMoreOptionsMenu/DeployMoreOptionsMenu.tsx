import { useEffect, useRef, useState, type ReactElement } from 'react';
import { StudioDropdown } from '@designer/components';
import {
  ArrowsCirclepathIcon,
  CloudSlashIcon,
  ExternalLinkIcon,
  MenuElipsisVerticalIcon,
} from '@designer/icons';
import { UndeployDialog } from '../UndeployDialog';
import { RestartAppDialog } from '../RestartAppDialog';
import classes from './DeployMoreOptionsMenu.module.css';
import { useTranslation } from 'react-i18next';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useDeployPermissionsQuery } from 'app-development/hooks/queries';
import type { RunningApp } from 'app-shared/types/api/RunningApp';

type DeployMoreOptionsMenuProps = {
  environment: string;
  envTitle: string;
  linkToEnv: string;
  /** Missing when the app does not run, though it can still be undeployed. */
  runningApp?: RunningApp;
};

export const DeployMoreOptionsMenu = ({
  linkToEnv,
  environment,
  envTitle,
  runningApp,
}: DeployMoreOptionsMenuProps): ReactElement => {
  const { t } = useTranslation();
  const restartableApp = useRestartableApp(runningApp, environment);
  const [isRestartDialogOpen, setIsRestartDialogOpen] = useState(false);
  const [isUndeployDialogOpen, setIsUndeployDialogOpen] = useState(false);
  const triggerRef = useReturnFocusAfter(isRestartDialogOpen || isUndeployDialogOpen);

  // The dialogs sit outside the menu, which closes when an item is chosen.
  return (
    <>
      <StudioDropdown
        triggerButtonRef={triggerRef}
        icon={<MenuElipsisVerticalIcon />}
        triggerButtonVariant='tertiary'
        triggerButtonAriaLabel={t('app_deployment.deploy_more_options_menu_label')}
        triggerButtonClassName={classes.trigger}
        placement='bottom-end'
      >
        {/* The items set their color, since the menu would otherwise take the color of the status alert it is in. */}
        <StudioDropdown.List>
          {restartableApp && (
            <StudioDropdown.Item>
              <StudioDropdown.Button
                data-color='accent'
                icon={<ArrowsCirclepathIcon />}
                onClick={() => setIsRestartDialogOpen(true)}
                disabled={restartableApp.status === 'updating'}
              >
                {t('app_deployment.restart_button')}
              </StudioDropdown.Button>
            </StudioDropdown.Item>
          )}
          <StudioDropdown.Item>
            {/* A button-styled link, so a visited link keeps the color of the other items. */}
            <StudioDropdown.Button asChild data-color='accent'>
              <a href={linkToEnv} rel='noopener noreferrer'>
                <span className={classes.linkContent}>
                  <ExternalLinkIcon aria-hidden />
                  {t('app_deployment.more_options_menu')}
                </span>
              </a>
            </StudioDropdown.Button>
          </StudioDropdown.Item>
        </StudioDropdown.List>
        <StudioDropdown.List>
          <StudioDropdown.Item>
            <StudioDropdown.Button
              data-color='danger'
              icon={<CloudSlashIcon />}
              onClick={() => setIsUndeployDialogOpen(true)}
            >
              {t('app_deployment.undeploy_button')}
            </StudioDropdown.Button>
          </StudioDropdown.Item>
        </StudioDropdown.List>
      </StudioDropdown>
      {restartableApp && (
        <RestartAppDialog
          runningApp={restartableApp}
          envTitle={envTitle}
          isOpen={isRestartDialogOpen}
          onClose={() => setIsRestartDialogOpen(false)}
        />
      )}
      <UndeployDialog
        environment={environment}
        envTitle={envTitle}
        isOpen={isUndeployDialogOpen}
        onClose={() => setIsUndeployDialogOpen(false)}
      />
    </>
  );
};

// The item that opened a dialog goes when the menu closes, so the browser would return focus to the page rather than
// the menu. Effects run child first, so this follows the dialog's own closing.
const useReturnFocusAfter = (isDialogOpen: boolean) => {
  const triggerRef = useRef<HTMLButtonElement>(null);
  const wasDialogOpen = useRef(false);
  useEffect(() => {
    if (wasDialogOpen.current && !isDialogOpen) triggerRef.current?.focus();
    wasDialogOpen.current = isDialogOpen;
  }, [isDialogOpen]);
  return triggerRef;
};

// The backend checks both again. Hiding the action saves the user a refusal.
const useRestartableApp = (
  runningApp: RunningApp | undefined,
  environment: string,
): RunningApp | undefined => {
  const { org, app } = useStudioEnvironmentParams();
  const { data: permissions = [] } = useDeployPermissionsQuery(org, app, {
    hideDefaultError: true,
  });
  const mayDeployHere = permissions.some(
    (permission) => permission.toLowerCase() === environment.toLowerCase(),
  );
  return runningApp?.canRestart === true && mayDeployHere ? runningApp : undefined;
};
