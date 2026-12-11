import { useState } from 'react';
import type { ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { StudioSelect, StudioTextarea } from '@designer/components';
import { useUpsertTextResourcesMutation } from 'app-shared/hooks/mutations/useUpsertTextResourcesMutation';
import { EDITOR_LANGUAGE } from '../../constants';
import { useAppBuilder } from '../../contexts/AppBuilderContext';
import { useLanguagesQuery } from '../../hooks/useLanguagesQuery';
import type { LayoutComponent } from '../../types';
import { setProperty } from '../../utils/layoutUtils';
import { buildScale, findScaleChoice, scaleChoices, toLines } from '../../utils/likertUtils';
import type { Scale, ScaleChoiceId } from '../../utils/likertUtils';
import { usePageEditing } from '../PageEditing/PageEditingContext';

export type LikertScaleSettingProps = {
  likert: LayoutComponent;
  /** The option texts in the edited language. */
  optionTexts: string[];
};

/**
 * The same choice of scale as when the table was added. A ready-made scale is saved in the app's
 * other languages too, so it is translated. Own options are written one per line.
 */
export function LikertScaleSetting({ likert, optionTexts }: LikertScaleSettingProps): ReactElement {
  const { t } = useTranslation();
  const { org, app } = useAppBuilder();
  const { pageName, updateComponent, saveTexts } = usePageEditing();
  const { data: languages = [] } = useLanguagesQuery(org, app);
  const { mutate: upsertTexts } = useUpsertTextResourcesMutation(org, app);
  const [choice, setChoice] = useState<ScaleChoiceId>(findScaleChoice(optionTexts));
  const textKeyForOption = (number: number): string => `${pageName}.${likert.id}.option${number}`;

  const applyScale = ({ options, columns, texts }: Scale): void => {
    const { [EDITOR_LANGUAGE]: editedTexts = {}, ...translations } = texts;
    saveTexts(editedTexts);
    Object.entries(translations)
      .filter(([language]) => languages.includes(language))
      .forEach(([language, translated]) =>
        upsertTexts({
          language,
          textResources: Object.entries(translated).map(([id, value]) => ({ id, value })),
        }),
      );
    updateComponent(likert.id, (current) =>
      setProperty(setProperty(current, 'options', options), 'columns', columns),
    );
  };

  const chooseScale = (id: ScaleChoiceId): void => {
    setChoice(id);
    if (id !== 'own') applyScale(buildScale(id, textKeyForOption));
  };

  return (
    <>
      <StudioSelect
        label={t('app_builder.likert.scale')}
        description={choice === 'own' ? undefined : t('app_builder.likert.scale_shared')}
        value={choice}
        onChange={(event) => chooseScale(event.target.value as ScaleChoiceId)}
      >
        {scaleChoices.map(({ id }) => (
          <StudioSelect.Option key={id} value={id}>
            {t(`app_builder.likert.scale_choice.${id}`)}
          </StudioSelect.Option>
        ))}
      </StudioSelect>
      {choice === 'own' && (
        <StudioTextarea
          label={t('app_builder.new_component.options')}
          description={t('app_builder.likert.own_options_hint')}
          rows={Math.max(3, optionTexts.length)}
          defaultValue={optionTexts.join('\n')}
          onBlur={(event) =>
            applyScale(buildScale('own', textKeyForOption, toLines(event.target.value)))
          }
        />
      )}
    </>
  );
}
