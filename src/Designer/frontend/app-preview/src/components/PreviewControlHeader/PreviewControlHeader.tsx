import type { ReactElement, ChangeEvent } from 'react';
import classes from './PreviewControlHeader.module.css';
import { useTranslation } from 'react-i18next';
import { useLayoutSetsQuery } from 'app-shared/hooks/queries/useLayoutSetsQuery';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { StudioSpinner, StudioSelect, StudioToggleGroup } from '@designer/components';
import { previewParties, usePreviewParty } from 'app-shared/hooks/usePreviewParty';
import type { PreviewPartyChoice } from 'app-shared/types/api/PreviewSession';

export type PreviewControlHeaderProps = {
  viewSize: 'desktop' | 'mobile';
  setViewSize: (value: any) => void;
  selectedLayoutSet: string | null;
  handleChangeLayoutSet: (value: string) => void;
};

export const PreviewControlHeader = ({
  viewSize,
  setViewSize,
  selectedLayoutSet,
  handleChangeLayoutSet,
}: PreviewControlHeaderProps): ReactElement => {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();
  const { data: layoutSets, isPending: loadingLayoutSets } = useLayoutSetsQuery(org, app);
  const { choice, automaticParty, setChoice } = usePreviewParty(org, app);

  const handleLayoutSetChange = (event: ChangeEvent<HTMLSelectElement>) => {
    handleChangeLayoutSet(event.target.value);
  };

  if (loadingLayoutSets) {
    return <StudioSpinner aria-hidden spinnerTitle={t('preview.loading_preview_controller')} />;
  }

  return (
    <div className={classes.wrapper}>
      <div className={classes.viewSizeButtons}>
        <StudioToggleGroup
          aria-label={t('preview.view_size')}
          onChange={setViewSize}
          value={viewSize}
          data-size='sm'
        >
          <StudioToggleGroup.Item value='desktop'>
            {t('preview.view_size_desktop')}
          </StudioToggleGroup.Item>
          <StudioToggleGroup.Item value='mobile'>
            {t('preview.view_size_mobile')}
          </StudioToggleGroup.Item>
        </StudioToggleGroup>
      </div>
      {layoutSets && (
        <div className={classes.layoutSetSelector}>
          <StudioSelect
            label={t('preview.select_task')}
            onChange={handleLayoutSetChange}
            value={selectedLayoutSet}
          >
            {layoutSets.map((layoutSet) => (
              <StudioSelect.Option key={layoutSet.id} value={layoutSet.id}>
                {layoutSet.id}
              </StudioSelect.Option>
            ))}
          </StudioSelect>
        </div>
      )}
      <div className={`${classes.layoutSetSelector} ${classes.partySelector}`}>
        <StudioSelect
          label={t('preview.test_as')}
          onChange={(event: ChangeEvent<HTMLSelectElement>) =>
            setChoice(event.target.value as PreviewPartyChoice)
          }
          value={choice}
        >
          <StudioSelect.Option value='automatic'>
            {t('preview.test_as_automatic', { party: t(`preview.test_as_${automaticParty}`) })}
          </StudioSelect.Option>
          {previewParties.map((party) => (
            <StudioSelect.Option key={party} value={party}>
              {t(`preview.test_as_${party}`)}
            </StudioSelect.Option>
          ))}
        </StudioSelect>
      </div>
    </div>
  );
};
