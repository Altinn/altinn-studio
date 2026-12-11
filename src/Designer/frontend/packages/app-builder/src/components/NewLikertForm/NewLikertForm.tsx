import { useState } from 'react';
import type { FormEvent, ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import {
  StudioButton,
  StudioHeading,
  StudioSelect,
  StudioTextarea,
  StudioTextfield,
} from '@designer/components';
import { getScaleTexts, scaleChoices, toLines } from '../../utils/likertUtils';
import type { NewLikertValues, ScaleChoiceId } from '../../utils/likertUtils';
import formClasses from '../NewComponentForm/NewComponentForm.module.css';

export type NewLikertFormProps = {
  isSaving: boolean;
  onAdd: (values: NewLikertValues) => void;
  onCancel: () => void;
};

/**
 * Asks only for what has no good default: a heading, a scale and the questions. The questions and
 * own options are written one per line, so a list can be pasted in. Nothing here names a field:
 * every table saves to the same list in the data model.
 */
export function NewLikertForm({ isSaving, onAdd, onCancel }: NewLikertFormProps): ReactElement {
  const { t } = useTranslation();
  const [title, setTitle] = useState<string>('');
  const [scaleChoice, setScaleChoice] = useState<ScaleChoiceId>('agree-dk');
  const [ownOptions, setOwnOptions] = useState<string>('');
  const [questions, setQuestions] = useState<string>('');
  const [isSubmitted, setIsSubmitted] = useState<boolean>(false);
  const isTitleMissing = isSubmitted && !title.trim();
  const isQuestionsMissing = isSubmitted && toLines(questions).length === 0;

  const handleSubmit = (event: FormEvent<HTMLFormElement>): void => {
    event.preventDefault();
    setIsSubmitted(true);
    if (isSaving || !title.trim() || toLines(questions).length === 0) return;
    onAdd({
      title: title.trim(),
      scaleChoice,
      ownOptions: toLines(ownOptions),
      questions: toLines(questions),
    });
  };

  return (
    <form
      className={formClasses.newComponentForm}
      data-size='sm'
      onSubmit={handleSubmit}
      onKeyDown={(event) => event.key === 'Escape' && onCancel()}
    >
      <StudioHeading level={2} data-size='xs'>
        {t('app_builder.likert.new_title')}
      </StudioHeading>
      <StudioTextfield
        label={t('app_builder.likert.heading')}
        placeholder={t('app_builder.likert.heading_placeholder')}
        value={title}
        error={isTitleMissing && t('app_builder.likert.heading_missing')}
        // The form opens because the user asked for it, so the heading takes focus.
        autoFocus
        onChange={(event) => setTitle(event.target.value)}
      />
      <StudioSelect
        label={t('app_builder.likert.scale')}
        description={scaleChoice === 'own' ? undefined : getScaleTexts(scaleChoice).join(' · ')}
        value={scaleChoice}
        onChange={(event) => setScaleChoice(event.target.value as ScaleChoiceId)}
      >
        {scaleChoices.map(({ id }) => (
          <StudioSelect.Option key={id} value={id}>
            {t(`app_builder.likert.scale_choice.${id}`)}
          </StudioSelect.Option>
        ))}
      </StudioSelect>
      {scaleChoice === 'own' && (
        <StudioTextarea
          label={t('app_builder.new_component.options')}
          description={t('app_builder.likert.own_options_hint')}
          rows={4}
          value={ownOptions}
          onChange={(event) => setOwnOptions(event.target.value)}
        />
      )}
      <StudioTextarea
        label={t('app_builder.likert.questions')}
        description={t('app_builder.likert.questions_hint')}
        rows={5}
        value={questions}
        error={isQuestionsMissing && t('app_builder.likert.questions_missing')}
        onChange={(event) => setQuestions(event.target.value)}
      />
      <div className={formClasses.buttons}>
        <StudioButton variant='tertiary' data-size='sm' onClick={onCancel}>
          {t('general.cancel')}
        </StudioButton>
        <StudioButton type='submit' variant='primary' data-size='sm' disabled={isSaving}>
          {t('app_builder.new_component.add')}
        </StudioButton>
      </div>
    </form>
  );
}
