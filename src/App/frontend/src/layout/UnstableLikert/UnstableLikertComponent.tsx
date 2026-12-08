import { BaseTable, getDescriptionId, getLabelId, RequiredIndicator } from '@app/form-component';
import { Expressions } from '@app/layout-contract/generated/expressions.generated';
import { Radio } from '@digdir/designsystemet-react';
import { v4 as uuidv4 } from 'uuid';

import type { PropsFromGenericComponent } from '..';

import { FormStore } from 'src/features/form/FormContext';
import { Lang } from 'src/features/language/Lang';
import { useCurrentLanguage } from 'src/features/language/LanguageProvider';
import { useLanguage } from 'src/features/language/useLanguage';
import { ComponentStructureWrapper } from 'src/layout/ComponentStructureWrapper';
import { LikertTitle } from 'src/layout/Likert/LikertComponent';
import classes from 'src/layout/Likert/LikertComponent.module.css';
import itemClasses from 'src/layout/LikertItem/LikertItemComponent.module.css';
import { getAnswers, getAnswerWrites } from 'src/layout/UnstableLikert/unstableLikertUtils';
import { useLikertQuestions } from 'src/layout/UnstableLikert/useLikertQuestions';
import { useIndexedId } from 'src/utils/layout/DataModelLocation';
import { useComponentConfig, useDataModelBindingsFor } from 'src/utils/layout/hooks';
import { useEvalExpression, useEvalOptionalText } from 'src/utils/layout/useEvalExpression';
import type { CompExternal } from 'src/layout/layout';
import type { LikertAnswer } from 'src/layout/UnstableLikert/unstableLikertUtils';

const dividerClasses = {
  before: classes.likertCellDividerStart,
  after: classes.likertCellDividerEnd,
  both: classes.likertCellDividerBoth,
};

export function UnstableLikertComponent({ baseComponentId }: PropsFromGenericComponent<'UnstableLikert'>) {
  const config = useComponentConfig(baseComponentId, 'UnstableLikert');
  const group = useDataModelBindingsFor(baseComponentId, 'UnstableLikert')?.group;
  const indexedId = useIndexedId(baseComponentId);
  const list = FormStore.data.useCurrentPick(group);
  const appendToList = FormStore.data.useAppendToList();
  const setMultiLeafValues = FormStore.data.useSetMultiLeafValues();
  const { langAsString } = useLanguage();
  const language = useCurrentLanguage();
  const required = useEvalExpression(config.required, Expressions.UnstableLikert.required);
  const readOnly = useEvalExpression(config.readOnly, Expressions.UnstableLikert.readOnly);
  const title = useEvalOptionalText(
    config.textResourceBindings?.title,
    Expressions.UnstableLikert.textResourceBindings.title,
  );
  const description = useEvalOptionalText(
    config.textResourceBindings?.description,
    Expressions.UnstableLikert.textResourceBindings.description,
  );
  const help = useEvalOptionalText(
    config.textResourceBindings?.help,
    Expressions.UnstableLikert.textResourceBindings.help,
  );
  const labelId = getLabelId(indexedId);
  const answers = getAnswers(list, config.category);
  const questions = useLikertQuestions(baseComponentId);

  // The text and the answer are saved as the user saw them, in the language they filled in.
  const saveAnswer = (answer: LikertAnswer): void => {
    if (!group) {
      return;
    }
    const at = (field: string) => ({ ...group, field });
    const { append, set } = getAnswerWrites({
      list,
      field: group.field,
      category: config.category,
      language,
      answer,
      newRowId: uuidv4,
    });
    if (append) {
      appendToList({ reference: at(append.field), newValue: append.value });
    }
    if (set.length > 0) {
      setMultiLeafValues({ changes: set.map(({ field, value }) => ({ reference: at(field), newValue: value })) });
    }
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

function getDividerClass(columns: CompExternal<'UnstableLikert'>['columns'], value: unknown): string | undefined {
  const divider = columns?.find((column) => column.value === String(value))?.divider;
  return divider && dividerClasses[divider];
}
