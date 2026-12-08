import { useState } from 'react';
import type { ReactElement } from 'react';
import { useTranslation } from 'react-i18next';
import { StudioParagraph, StudioTextfield } from '@designer/components';
import { useAppBuilder } from '../../contexts/AppBuilderContext';
import { useLikertQuestions } from '../../hooks/useLikertQuestions';
import type { LayoutComponent } from '../../types';
import { getComponentText } from '../../utils/componentUtils';
import { setProperty } from '../../utils/layoutUtils';
import {
  getCategory,
  getLikertCategories,
  getQuestionKey,
  getReceiverExample,
} from '../../utils/likertUtils';
import { getInlineOptions } from '../../utils/optionUtils';
import { usePageEditing } from '../PageEditing/PageEditingContext';
import classes from './LikertSettings.module.css';

export type LikertReceiverSettingProps = {
  likert: LayoutComponent;
};

/**
 * What the receiver gets, shown as the data itself, and the keys it is found by: the category,
 * which tells this table apart from others in the same list, and a key per question. Both are made
 * from the texts when they are added, so most people never need to change them.
 */
export function LikertReceiverSetting({ likert }: LikertReceiverSettingProps): ReactElement {
  const { t } = useTranslation();
  const { texts, layouts } = useAppBuilder();
  const { updateComponent } = usePageEditing();
  const { questions } = useLikertQuestions(likert);
  const category = getCategory(likert);
  const questionKeys = questions.map(getQuestionKey);
  const questionText = (question: LayoutComponent): string =>
    getComponentText(question, texts) ?? '';
  const firstOption = getInlineOptions(likert)[0];
  const example = getReceiverExample(
    category,
    questions.map((question) => ({ key: getQuestionKey(question), text: questionText(question) })),
    firstOption && { value: String(firstOption.value), text: texts[firstOption.label] ?? '' },
  );

  return (
    <>
      <StudioParagraph data-size='xs'>{t('app_builder.likert.receiver_explained')}</StudioParagraph>
      <pre className={classes.example} aria-label={t('app_builder.likert.receiver_example_label')}>
        {JSON.stringify(example, null, 2)}
      </pre>
      <KeyField
        label={t('app_builder.likert.category')}
        description={t('app_builder.likert.category_hint')}
        value={category}
        taken={getLikertCategories(layouts).filter((taken) => taken !== category)}
        missingText={t('app_builder.likert.category_missing')}
        takenText={(value) => t('app_builder.likert.category_taken', { category: value })}
        onSave={(value) =>
          updateComponent(likert.id, (current) => setProperty(current, 'category', value))
        }
      />
      <StudioParagraph data-size='xs'>{t('app_builder.likert.question_keys_hint')}</StudioParagraph>
      {questions.map((question, index) => (
        <KeyField
          key={question.id}
          label={questionText(question)}
          value={questionKeys[index]}
          taken={questionKeys.filter((_, otherIndex) => otherIndex !== index)}
          missingText={t('app_builder.likert.question_key_missing')}
          takenText={(value) => t('app_builder.likert.question_key_taken', { key: value })}
          onSave={(value) =>
            updateComponent(question.id, (current) => setProperty(current, 'key', value))
          }
        />
      ))}
    </>
  );
}

type KeyFieldProps = {
  label: string;
  description?: string;
  value: string;
  /** Keys used elsewhere, which this one must differ from. */
  taken: string[];
  missingText: string;
  takenText: (value: string) => string;
  onSave: (value: string) => void;
};

/** A key that tells something apart in the saved data, saved on blur when it is filled in and free. */
function KeyField({
  value,
  taken,
  missingText,
  takenText,
  onSave,
  ...field
}: KeyFieldProps): ReactElement {
  const [draft, setDraft] = useState<string>(value);
  const key = draft.trim();
  const error = !key ? missingText : taken.includes(key) && takenText(key);

  return (
    <StudioTextfield
      {...field}
      value={draft}
      error={error}
      onChange={(event) => setDraft(event.target.value)}
      onBlur={() => !error && key !== value && onSave(key)}
    />
  );
}
