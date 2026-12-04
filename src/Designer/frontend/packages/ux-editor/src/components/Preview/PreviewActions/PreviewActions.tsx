import { useTranslation } from 'react-i18next';
import { StudioButton, StudioDropdown, StudioLinkButton, StudioTag } from '@designer/components';
import {
  ArrowCirclepathIcon,
  CheckmarkIcon,
  ExternalLinkIcon,
  MenuElipsisVerticalIcon,
  PencilIcon,
  SidebarRightIcon,
} from '@designer/icons';
import classes from './PreviewActions.module.css';
import { PackagesRouter } from 'app-shared/navigation/PackagesRouter';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useSearchParams } from 'react-router-dom';
import { previewParties, usePreviewParty } from 'app-shared/hooks/usePreviewParty';
import type { PreviewPartyChoice } from 'app-shared/types/api/PreviewSession';

const choices: PreviewPartyChoice[] = ['automatic', ...previewParties];

export type PreviewActionsProps = {
  toggleTitle?: string;
  className: string;
  onCollapseToggle: () => void;
  /** Starts preview over. Without it, the actions have no menu, as when preview is collapsed or shows no page. */
  onStartOver?: () => void;
  /** Opens the form data of the instance in preview, which the menu has when it is given. */
  onEditFormData?: () => void;
};

export const PreviewActions = ({
  toggleTitle,
  className,
  onCollapseToggle,
  onStartOver,
  onEditFormData,
}: PreviewActionsProps) => {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();
  const { choice, automaticParty, setChoice } = usePreviewParty(org, app);
  const choiceText = (candidate: PreviewPartyChoice): string =>
    candidate === 'automatic'
      ? t('preview.test_as_automatic', { party: t(`preview.test_as_${automaticParty}`) })
      : t(`preview.test_as_${candidate}`);
  const packagesRouter = new PackagesRouter({ org, app });
  const [searchParams] = useSearchParams();
  const layout = searchParams?.get('layout');
  const previewLinkQueryParams = layout ? `?layout=${layout}` : '';
  const previewLink: string = `${packagesRouter.getPackageNavigationUrl('preview')}${previewLinkQueryParams}`;

  return (
    <div className={className}>
      <StudioButton
        variant='tertiary'
        data-color='neutral'
        icon={<SidebarRightIcon aria-hidden />}
        title={toggleTitle}
        onClick={onCollapseToggle}
      />
      <StudioLinkButton
        variant='tertiary'
        className={classes.previewInNewTabButton}
        title={t('ux_editor.open_preview_in_new_tab')}
        href={previewLink}
        target='_blank'
        rel='noopener noreferrer'
      >
        <ExternalLinkIcon aria-hidden />
      </StudioLinkButton>
      {onStartOver && (
        <div className={classes.menu}>
          {choice !== 'automatic' && (
            <StudioTag data-size='sm' data-color='info'>
              {t('preview.test_as_chosen', { party: choiceText(choice) })}
            </StudioTag>
          )}
          <StudioDropdown
            icon={<MenuElipsisVerticalIcon />}
            triggerButtonVariant='tertiary'
            triggerButtonTitle={t('ux_editor.preview.options')}
          >
            <StudioDropdown.List>
              <StudioDropdown.Item>
                <StudioDropdown.Button
                  role='menuitem'
                  icon={<ArrowCirclepathIcon aria-hidden />}
                  onClick={onStartOver}
                >
                  {t('ux_editor.preview.start_over')}
                </StudioDropdown.Button>
              </StudioDropdown.Item>
              {onEditFormData && (
                <StudioDropdown.Item>
                  <StudioDropdown.Button
                    role='menuitem'
                    icon={<PencilIcon aria-hidden />}
                    onClick={onEditFormData}
                  >
                    {t('ux_editor.preview.edit_form_data')}
                  </StudioDropdown.Button>
                </StudioDropdown.Item>
              )}
            </StudioDropdown.List>
            <StudioDropdown.Heading>{t('preview.test_as')}</StudioDropdown.Heading>
            <StudioDropdown.List>
              {choices.map((candidate) => (
                <StudioDropdown.Item key={candidate}>
                  <StudioDropdown.Button
                    role='menuitemradio'
                    aria-checked={candidate === choice}
                    icon={candidate === choice ? <CheckmarkIcon aria-hidden /> : undefined}
                    onClick={() => setChoice(candidate)}
                  >
                    {choiceText(candidate)}
                  </StudioDropdown.Button>
                </StudioDropdown.Item>
              ))}
            </StudioDropdown.List>
          </StudioDropdown>
        </div>
      )}
    </div>
  );
};
