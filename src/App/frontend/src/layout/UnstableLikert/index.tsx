import { forwardRef } from 'react';
import type { JSX } from 'react';

import { evalExpr } from 'src/features/expressions';
import { ExprVal } from 'src/features/expressions/types';
import { FrontendValidationSource, ValidationMask } from 'src/features/validation';
import { readDataFromState } from 'src/features/validation/nodeValidation/readDataFromState';
import { UnstableLikertDef } from 'src/layout/UnstableLikert/config.def.generated';
import { UnstableLikertComponent } from 'src/layout/UnstableLikert/UnstableLikertComponent';
import { getAnswers } from 'src/layout/UnstableLikert/unstableLikertUtils';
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

export class UnstableLikert extends UnstableLikertDef {
  render = forwardRef<HTMLElement, PropsFromGenericComponent<'UnstableLikert'>>(
    function LayoutComponentUnstableLikertRender(props, _): JSX.Element | null {
      return <UnstableLikertComponent {...props} />;
    },
  );

  validateDataModelBindings(
    baseComponentId: string,
    bindings: IDataModelBindings<'UnstableLikert'>,
    { lookupBinding, layoutLookups }: DataModelBindingValidationContext,
  ): string[] {
    const [errors] = validateDataModelBindingsAny(baseComponentId, bindings, lookupBinding, layoutLookups, 'group', [
      'array',
    ]);
    return errors ?? [];
  }

  claimChildren(props: ChildClaimerProps<'UnstableLikert'>): void {
    claimNonRepeatingChildren(props, props.item.children, { componentType: 'UnstableLikert' });
  }

  // Required applies to the whole table: every question must be answered.
  validateEmptyField({
    component,
    formState,
    expressionDataSources,
  }: ComponentValidationContext<'UnstableLikert'>): ComponentValidation[] {
    const required = evalExpr(component.required, expressionDataSources, {
      returnType: ExprVal.Boolean,
      defaultValue: false,
    });
    const answers = getAnswers(readDataFromState(formState, component.dataModelBindings?.group), component.category);
    if (!required || component.children.every((id) => answers[id])) {
      return [];
    }
    const title = component.textResourceBindings?.title;
    return [
      {
        source: FrontendValidationSource.EmptyField,
        bindingKey: 'group',
        message: {
          key: 'form_filler.error_required',
          params: [{ key: typeof title === 'string' ? title : '', makeLowerCase: true }],
        },
        severity: 'error',
        category: ValidationMask.Required,
      },
    ];
  }
}
