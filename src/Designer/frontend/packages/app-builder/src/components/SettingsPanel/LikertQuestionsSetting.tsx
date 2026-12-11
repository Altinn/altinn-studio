import { useState } from 'react';
import type { FormEvent, ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { StudioButton, StudioTextarea, StudioTextfield } from '@designer/components';
import { ArrowDownIcon, ArrowUpIcon, PlusIcon, TrashIcon } from '@designer/icons';
import { useAppBuilder } from '../../contexts/AppBuilderContext';
import { useLikertQuestions } from '../../hooks/useLikertQuestions';
import type { LayoutComponent } from '../../types';
import { getComponentText, getTextKey } from '../../utils/componentUtils';
import { toLines } from '../../utils/likertUtils';
import { usePageEditing } from '../PageEditing/PageEditingContext';
import { SettingsSection } from './SettingsPanelFrame';
import classes from './LikertSettings.module.css';

export type LikertQuestionsSettingProps = {
  likert: LayoutComponent;
};

/** The questions of the table: reworded, moved and removed one at a time, and added one per line. */
export function LikertQuestionsSetting({ likert }: LikertQuestionsSettingProps): ReactElement {
  const { t } = useTranslation();
  const { texts } = useAppBuilder();
  const { saveTexts } = usePageEditing();
  const { questions, addQuestions, moveQuestion, removeQuestion } = useLikertQuestions(likert);
  const [newQuestions, setNewQuestions] = useState<string>('');

  const handleAdd = (event: FormEvent<HTMLFormElement>): void => {
    event.preventDefault();
    addQuestions(toLines(newQuestions));
    setNewQuestions('');
  };

  return (
    <SettingsSection title={t('app_builder.likert.questions')}>
      <ol className={classes.rows}>
        {questions.map((question, index) => {
          const textKey = getTextKey(question, 'title');
          const text = getComponentText(question, texts) ?? '';
          const number = index + 1;
          const actions = [
            {
              icon: <ArrowUpIcon />,
              label: 'move_up',
              disabled: index === 0,
              onClick: () => moveQuestion(question.id, -1),
            },
            {
              icon: <ArrowDownIcon />,
              label: 'move_down',
              disabled: number === questions.length,
              onClick: () => moveQuestion(question.id, 1),
            },
            {
              icon: <TrashIcon />,
              label: 'remove_question',
              disabled: false,
              onClick: () => removeQuestion(question.id),
            },
          ];
          return (
            <li key={question.id} className={classes.row}>
              <StudioTextfield
                key={text}
                aria-label={t('app_builder.likert.question', { number })}
                defaultValue={text}
                onBlur={(event) => {
                  const value = event.target.value.trim();
                  if (textKey && value && value !== text) saveTexts({ [textKey]: value });
                }}
              />
              <div className={classes.rowActions}>
                {actions.map(({ icon, label, disabled, onClick }) => (
                  <StudioButton
                    key={label}
                    variant='tertiary'
                    data-size='sm'
                    icon={icon}
                    disabled={disabled}
                    aria-label={t(`app_builder.likert.${label}`, { number })}
                    onClick={onClick}
                  />
                ))}
              </div>
            </li>
          );
        })}
      </ol>
      <form className={classes.addQuestions} onSubmit={handleAdd}>
        <StudioTextarea
          label={t('app_builder.likert.new_question')}
          description={t('app_builder.likert.questions_hint')}
          rows={2}
          value={newQuestions}
          onChange={(event) => setNewQuestions(event.target.value)}
        />
        <StudioButton
          type='submit'
          variant='tertiary'
          data-size='sm'
          icon={<PlusIcon />}
          disabled={toLines(newQuestions).length === 0}
        >
          {t('app_builder.likert.add_question')}
        </StudioButton>
      </form>
    </SettingsSection>
  );
}
