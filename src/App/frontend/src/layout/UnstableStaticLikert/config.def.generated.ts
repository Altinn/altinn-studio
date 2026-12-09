import type { JSX } from 'react';

import { FormComponent } from 'src/layout/LayoutComponent';
import type { DataModelBindingValidationContext } from 'src/layout';
import type { IDataModelBindings } from 'src/layout/layout';
import type { SummaryRendererProps } from 'src/layout/LayoutComponent';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

export abstract class UnstableStaticLikertDef extends FormComponent<'UnstableStaticLikert'> {
  protected readonly type = 'UnstableStaticLikert';

  abstract renderSummary(props: SummaryRendererProps): JSX.Element | null;

  abstract renderSummary2(props: Summary2Props): JSX.Element | null;

  // You must implement this because the component has data model bindings defined
  abstract validateDataModelBindings(
    baseComponentId: string,
    bindings: IDataModelBindings<'UnstableStaticLikert'>,
    context: DataModelBindingValidationContext,
  ): string[];
}

// Source hash: 5116a090608bfc76a8fe889d6eac78701c98e58f0f4378c9d0adf756b8681c4f
