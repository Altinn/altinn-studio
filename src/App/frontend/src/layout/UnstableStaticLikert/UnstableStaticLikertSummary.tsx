import { Expressions } from '@app/layout-contract/generated/expressions.generated';

import { FormStore } from 'src/features/form/FormContext';
import { Lang } from 'src/features/language/Lang';
import { useUnifiedValidationsForNode } from 'src/features/validation/selectors/unifiedValidationsForNode';
import { validationsOfSeverity } from 'src/features/validation/utils';
import { SingleValueSummary } from 'src/layout/Summary2/CommonSummaryComponents/SingleValueSummary';
import { EmptyChildrenBoundary, useReportSummaryRender } from 'src/layout/Summary2/isEmpty/EmptyChildrenContext';
import { SummaryContains, SummaryFlexForContainer } from 'src/layout/Summary2/SummaryComponent2/ComponentSummary';
import { useSummaryProp } from 'src/layout/Summary2/summaryStoreContext';
import { getAnswers } from 'src/layout/UnstableStaticLikert/unstableStaticLikertUtils';
import { useLikertQuestions } from 'src/layout/UnstableStaticLikert/useLikertQuestions';
import { useComponentConfig, useDataModelBindingsFor } from 'src/utils/layout/hooks';
import { useEvalExpression, useEvalOptionalText } from 'src/utils/layout/useEvalExpression';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

/** The heading, and each question with the answer chosen, as the summary page and the PDF show them. */
export function UnstableStaticLikertSummary(props: Summary2Props) {
  return (
    <EmptyChildrenBoundary>
      <Summary {...props} />
    </EmptyChildrenBoundary>
  );
}

function Summary({ targetBaseComponentId }: Summary2Props) {
  const config = useComponentConfig(targetBaseComponentId, 'UnstableStaticLikert');
  const group = useDataModelBindingsFor(targetBaseComponentId, 'UnstableStaticLikert')?.group;
  const answers = getAnswers(FormStore.data.useDebouncedPick(group), config.category);
  const questions = useLikertQuestions(targetBaseComponentId);
  const isCompact = useSummaryProp('isCompact');
  const hideEmptyFields = useSummaryProp('hideEmptyFields');
  const errors = validationsOfSeverity(useUnifiedValidationsForNode(targetBaseComponentId), 'error');
  const readOnly = useEvalExpression(config.readOnly, Expressions.UnstableStaticLikert.readOnly);
  const title = useEvalOptionalText(
    config.textResourceBindings?.title,
    Expressions.UnstableStaticLikert.textResourceBindings.title,
  );
  const required = useEvalExpression(config.required, Expressions.UnstableStaticLikert.required);
  const answered = questions.filter((question) => answers[question.key]);
  useReportSummaryRender(
    answered.length > 0
      ? SummaryContains.SomeUserContent
      : required
        ? SummaryContains.EmptyValueRequired
        : SummaryContains.EmptyValueNotRequired,
  );
  const labelFor = (value: string) => config.options.find((option) => String(option.value) === value)?.label;

  return (
    <SummaryFlexForContainer
      targetBaseId={targetBaseComponentId}
      hideWhen={hideEmptyFields}
    >
      <SingleValueSummary
        title={<Lang id={title} />}
        targetBaseComponentId={targetBaseComponentId}
        errors={errors}
        hideEditButton={readOnly}
        isCompact={isCompact}
        emptyFieldText={undefined}
        multiline
        displayData={
          answered.length > 0 &&
          answered.map((question) => (
            <span
              key={question.id}
              style={{ display: 'block' }}
            >
              <Lang id={question.title} />: <Lang id={labelFor(answers[question.key])} />
            </span>
          ))
        }
      />
    </SummaryFlexForContainer>
  );
}
