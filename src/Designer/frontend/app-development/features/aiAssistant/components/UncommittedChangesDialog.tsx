import { useId, useState, type ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import {
  StudioButton,
  StudioDialog,
  StudioHeading,
  StudioParagraph,
  StudioSpinner,
} from '@designer/components';
import type { UserMessage } from '@designer/assistant';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useRepoMetadataQuery, useRepoStatusQuery } from 'app-shared/hooks/queries';
import { usePreviewContext } from 'app-shared/contexts/PreviewContext';
import type { RepoStatus } from 'app-shared/types/RepoStatus';
import { GiteaHeaderContextProvider } from 'app-shared/components/GiteaHeader/context/GiteaHeaderContext';
import { VersionControlButtonsContextProvider } from 'app-shared/components/GiteaHeader/VersionControlButtons/context';
import { CommitAndPushContent } from 'app-shared/components/GiteaHeader/VersionControlButtons/components/ShareChangesPopover/CommitAndPushContent';
import { useGenerateDataModelsBeforeShare } from 'app-development/features/appBuilder/useGenerateDataModelsBeforeShare';
import classes from './UncommittedChangesDialog.module.css';

// Ignored files are never shared, so they do not count.
export const hasUncommittedChanges = (repoStatus: RepoStatus): boolean =>
  repoStatus.contentStatus.some((file) => file.fileStatus !== 'Ignored');

export type UncommittedChangesDialogProps = {
  /** The message that waits for the user's choice. The dialog is open while there is one. */
  message: UserMessage | null;
  onSend: (message: UserMessage) => void;
  /** The user closed the dialog without sending the message. */
  onClose: (message: UserMessage) => void;
};

type Step = 'choice' | 'preparing' | 'sharing';

/**
 * The assistant works on top of the user's changes that are not shared. Undoing the assistant's changes then
 * also undoes the user's own, so the dialog offers Studio's "Del endringer" form first.
 */
export function UncommittedChangesDialog({
  message,
  onSend,
  onClose,
}: UncommittedChangesDialogProps): ReactElement {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();
  const { data: currentRepo } = useRepoMetadataQuery(org, app);
  const { data: repoStatus, refetch: refetchRepoStatus } = useRepoStatusQuery(org, app);
  const { doReloadPreview } = usePreviewContext();
  const generateDataModels = useGenerateDataModelsBeforeShare(org, app);
  const [step, setStep] = useState<Step>('choice');
  const headingId = useId();

  const finish = (callback: (message: UserMessage) => void) => {
    setStep('choice');
    callback(message);
  };

  // As the header's share button does, so the form lists the generated data model files too.
  const startSharing = async () => {
    setStep('preparing');
    try {
      await generateDataModels?.();
    } catch (error) {
      // Sharing must still be possible when the preparation fails.
      console.error(error);
    }
    await refetchRepoStatus();
    setStep('sharing');
  };

  // The form shows its own error when the share fails, and calls this either way.
  const sendIfShared = async () => {
    const { data } = await refetchRepoStatus();
    if (data && !hasUncommittedChanges(data)) finish(onSend);
  };

  return (
    <StudioDialog
      open={!!message}
      onClose={() => finish(onClose)}
      closeButton={t('general.close')}
      aria-labelledby={headingId}
    >
      <StudioDialog.Block>
        <StudioHeading level={2} id={headingId}>
          {t('ai_assistant.uncommitted_changes_heading')}
        </StudioHeading>
      </StudioDialog.Block>
      <StudioDialog.Block>
        {step === 'choice' && (
          <>
            <StudioParagraph spacing>
              {t('ai_assistant.uncommitted_changes_description')}
            </StudioParagraph>
            <div className={classes.buttons}>
              {currentRepo?.permissions?.push && (
                <StudioButton onClick={startSharing}>
                  {t('ai_assistant.uncommitted_changes_share_first')}
                </StudioButton>
              )}
              <StudioButton variant='secondary' onClick={() => finish(onSend)}>
                {t('ai_assistant.uncommitted_changes_continue')}
              </StudioButton>
            </div>
          </>
        )}
        {step === 'preparing' && (
          <StudioSpinner aria-hidden spinnerTitle={t('sync_header.controlling_service_status')} />
        )}
        {step === 'sharing' && repoStatus && (
          <GiteaHeaderContextProvider owner={org} repoName={app}>
            <VersionControlButtonsContextProvider
              currentRepo={currentRepo}
              repoStatus={repoStatus}
              onPullSuccess={doReloadPreview}
            >
              <CommitAndPushContent
                onClosePopover={sendIfShared}
                fileChanges={repoStatus.contentStatus}
              />
            </VersionControlButtonsContextProvider>
          </GiteaHeaderContextProvider>
        )}
      </StudioDialog.Block>
    </StudioDialog>
  );
}
