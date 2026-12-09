import { BaseTable, getDescriptionId, getLabelId, RequiredIndicator } from '@app/form-component';
import { Expressions } from '@app/layout-contract/generated/expressions.generated';
import { Radio } from '@digdir/designsystemet-react';
import { v4 as uuidv4 } from 'uuid';

import type { PropsFromGenericComponent } from '..';

import { FormStore } from 'src/features/form/FormContext';
import { ALTINN_ROW_ID } from 'src/features/formData/types';
import { Lang } from 'src/features/language/Lang';
import { useCurrentLanguage } from 'src/features/language/LanguageProvider';
import { useLanguage } from 'src/features/language/useLanguage';
import { ComponentStructureWrapper } from 'src/layout/ComponentStructureWrapper';
import { LikertTitle } from 'src/layout/Likert/LikertComponent';
import classes from 'src/layout/Likert/LikertComponent.module.css';
import itemClasses from 'src/layout/LikertItem/LikertItemComponent.module.css';
import { findAnswer, getAnswers } from 'src/layout/UnstableStaticLikert/unstableStaticLikertUtils';
import { useLikertQuestions } from 'src/layout/UnstableStaticLikert/useLikertQuestions';
import { useIndexedId } from 'src/utils/layout/DataModelLocation';
import { useComponentConfig, useDataModelBindingsFor } from 'src/utils/layout/hooks';
import { useEvalExpression, useEvalOptionalText } from 'src/utils/layout/useEvalExpression';
import type { CompExternal } from 'src/layout/layout';
import type { SavedQuestion } from 'src/layout/UnstableStaticLikert/unstableStaticLikertUtils';

/** New rows get their row id here, as other lists in the form do, so the form can match them to the saved data. */
const withRowId = <T extends object>(row: T) => ({ [ALTINN_ROW_ID]: uuidv4(), ...row });

const dividerClasses = {
  before: classes.likertCellDividerStart,
  after: classes.likertCellDividerEnd,
  both: classes.likertCellDividerBoth,
};

export function UnstableStaticLikertComponent({ baseComponentId }: PropsFromGenericComponent<'UnstableStaticLikert'>) {
  const config = useComponentConfig(baseComponentId, 'UnstableStaticLikert');
  const group = useDataModelBindingsFor(baseComponentId, 'UnstableStaticLikert')?.group;
  const indexedId = useIndexedId(baseComponentId);
  const list = FormStore.data.useCurrentPick(group);
  const appendToList = FormStore.data.useAppendToList();
  const setMultiLeafValues = FormStore.data.useSetMultiLeafValues();
  const { langAsString } = useLanguage();
  const language = useCurrentLanguage();
  const required = useEvalExpression(config.required, Expressions.UnstableStaticLikert.required);
  const readOnly = useEvalExpression(config.readOnly, Expressions.UnstableStaticLikert.readOnly);
  const title = useEvalOptionalText(
    config.textResourceBindings?.title,
    Expressions.UnstableStaticLikert.textResourceBindings.title,
  );
  const description = useEvalOptionalText(
    config.textResourceBindings?.description,
    Expressions.UnstableStaticLikert.textResourceBindings.description,
  );
  const help = useEvalOptionalText(
    config.textResourceBindings?.help,
    Expressions.UnstableStaticLikert.textResourceBindings.help,
  );
  const labelId = getLabelId(indexedId);
  const answers = getAnswers(list, config.category);
  const questions = useLikertQuestions(baseComponentId);

  // The question and the answer are saved as the user saw them, in the language they filled in.
  const saveAnswer = (question: SavedQuestion): void => {
    if (!group) {
      return;
    }
    const at = (field: string) => ({ ...group, field });
    const { tableIndex, questionIndex } = findAnswer(list, config.category, question.id);

    if (tableIndex === -1) {
      const table = { category: config.category, language, questions: [withRowId(question)] };
      appendToList({ reference: group, newValue: withRowId(table) });
      return;
    }

    const table = `${group.field}[${tableIndex}]`;
    if (questionIndex === -1) {
      appendToList({ reference: at(`${table}.questions`), newValue: withRowId(question) });
      setMultiLeafValues({ changes: [{ reference: at(`${table}.language`), newValue: language }] });
      return;
    }

    const saved = `${table}.questions[${questionIndex}]`;
    setMultiLeafValues({
      changes: [
        { reference: at(`${table}.language`), newValue: language },
        { reference: at(`${saved}.text`), newValue: question.text },
        { reference: at(`${saved}.answer`), newValue: question.answer },
        { reference: at(`${saved}.answerText`), newValue: question.answerText },
      ],
    });
  };

  return (
    <ComponentStructureWrapper baseComponentId={baseComponentId}>
      <BaseTable
        id={indexedId}
        border
        shadow
        headerBackground='tintedThead'
        headerDivider='light'
        headerPadding='medium'
        rowDivider='light'
        cellPadding='large'
        lookReachesNestedTables='all'
        className={classes.likertTable}
        aria-labelledby={title ? labelId : undefined}
        aria-describedby={description ? getDescriptionId(indexedId) : undefined}
      >
        {title && (
          <caption className={classes.likertHeading}>
            <LikertTitle
              title={title}
              description={description}
              help={help}
              componentId={indexedId}
              labelId={labelId}
              indicator={
                <RequiredIndicator
                  required={required}
                  readOnly={readOnly}
                />
              }
            />
          </caption>
        )}
        <BaseTable.Head>
          <BaseTable.Row>
            <BaseTable.HeaderCell scope='col'>
              <span className='sr-only'>
                <Lang id='likert.left_column_default_header_text' />
              </span>
            </BaseTable.HeaderCell>
            {config.options.map((option, index) => (
              <BaseTable.HeaderCell
                key={String(option.value)}
                scope='col'
                id={`${indexedId}-column-${index}`}
                className={getDividerClass(config.columns, option.value)}
              >
                <Lang id={option.label} />
              </BaseTable.HeaderCell>
            ))}
          </BaseTable.Row>
        </BaseTable.Head>
        <BaseTable.Body>
          {questions.map((question) => (
            <BaseTable.Row key={question.id}>
              <BaseTable.Cell
                id={getLabelId(question.id)}
                role='rowheader'
              >
                <Lang id={question.title} />
              </BaseTable.Cell>
              {config.options.map((option, index) => (
                <BaseTable.Cell
                  key={String(option.value)}
                  className={getDividerClass(config.columns, option.value)}
                >
                  <div className={itemClasses.likertRadioButton}>
                    <Radio
                      name={`${indexedId}-${question.id}`}
                      value={String(option.value)}
                      checked={answers[question.key] === String(option.value)}
                      readOnly={readOnly}
                      aria-labelledby={`${getLabelId(question.id)} ${indexedId}-column-${index}`}
                      onChange={() =>
                        saveAnswer({
                          id: question.key,
                          text: langAsString(question.title),
                          answer: String(option.value),
                          answerText: langAsString(option.label),
                        })
                      }
                    />
                  </div>
                </BaseTable.Cell>
              ))}
            </BaseTable.Row>
          ))}
        </BaseTable.Body>
      </BaseTable>
    </ComponentStructureWrapper>
  );
}

function getDividerClass(columns: CompExternal<'UnstableStaticLikert'>['columns'], value: unknown): string | undefined {
  const divider = columns?.find((column) => column.value === String(value))?.divider;
  return divider && dividerClasses[divider];
}
