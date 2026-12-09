import { forwardRef } from 'react';
import type { JSX } from 'react';

import { evalExpr } from 'src/features/expressions';
import { ExprVal } from 'src/features/expressions/types';
import { FrontendValidationSource, ValidationMask } from 'src/features/validation';
import { readDataFromState } from 'src/features/validation/nodeValidation/readDataFromState';
import { UnstableStaticLikertDef } from 'src/layout/UnstableStaticLikert/config.def.generated';
import { UnstableStaticLikertComponent } from 'src/layout/UnstableStaticLikert/UnstableStaticLikertComponent';
import { UnstableStaticLikertSummary } from 'src/layout/UnstableStaticLikert/UnstableStaticLikertSummary';
import { isEveryQuestionAnswered } from 'src/layout/UnstableStaticLikert/unstableStaticLikertUtils';
import { claimNonRepeatingChildren } from 'src/utils/layout/plugins/claimNonRepeatingChildren';
import { validateDataModelBindingsAny } from 'src/utils/layout/validation/utils';
import type { ComponentValidation } from 'src/features/validation';
import type {
  ComponentValidationContext,
  DataModelBindingValidationContext,
  PropsFromGenericComponent,
} from 'src/layout';
import type { IDataModelBindings } from 'src/layout/layout';
import type { ChildClaimerProps } from 'src/layout/LayoutComponent';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

export class UnstableStaticLikert extends UnstableStaticLikertDef {
  render = forwardRef<HTMLElement, PropsFromGenericComponent<'UnstableStaticLikert'>>(
    function LayoutComponentUnstableStaticLikertRender(props, _): JSX.Element | null {
      return <UnstableStaticLikertComponent {...props} />;
    },
  );

  validateDataModelBindings(
    baseComponentId: string,
    bindings: IDataModelBindings<'UnstableStaticLikert'>,
    { lookupBinding, layoutLookups }: DataModelBindingValidationContext,
  ): string[] {
    const [errors] = validateDataModelBindingsAny(baseComponentId, bindings, lookupBinding, layoutLookups, 'group', [
      'array',
    ]);
    return errors ?? [];
  }

  // The old Summary component is deprecated, so the table is only shown in Summary2 and the PDF.
  renderSummary(): JSX.Element | null {
    return null;
  }

  renderSummary2(props: Summary2Props): JSX.Element | null {
    return <UnstableStaticLikertSummary {...props} />;
  }

  claimChildren(props: ChildClaimerProps<'UnstableStaticLikert'>): void {
    claimNonRepeatingChildren(props, props.item.children, { componentType: 'UnstableStaticLikert' });
  }

  // Required applies to the whole table: every question must be answered.
  validateEmptyField({
    component,
    formState,
    expressionDataSources,
  }: ComponentValidationContext<'UnstableStaticLikert'>): ComponentValidation[] {
    const required = evalExpr(component.required, expressionDataSources, {
      returnType: ExprVal.Boolean,
      defaultValue: false,
    });
    const lookups = expressionDataSources.layout.getLookups();
    const questionKeys = component.children.map(
      (id) => lookups?.getComponent(id, 'UnstableStaticLikertItem').key ?? '',
    );
    const list = readDataFromState(formState, component.dataModelBindings?.group);
    if (!required || isEveryQuestionAnswered(list, component.category, questionKeys)) {
      return [];
    }
    return [
      {
        source: FrontendValidationSource.EmptyField,
        bindingKey: 'group',
        message: { key: 'likert.error_answer_all' },
        severity: 'error',
        category: ValidationMask.Required,
      },
    ];
  }
}
