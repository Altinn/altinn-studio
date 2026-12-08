import type { JSX } from 'react';

import { FormComponent } from 'src/layout/LayoutComponent';
import type { DataModelBindingValidationContext } from 'src/layout';
import type { IDataModelBindings } from 'src/layout/layout';
import type { SummaryRendererProps } from 'src/layout/LayoutComponent';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

export abstract class UnstableLikertDef extends FormComponent<'UnstableLikert'> {
  protected readonly type = 'UnstableLikert';

  abstract renderSummary(props: SummaryRendererProps): JSX.Element | null;

  abstract renderSummary2(props: Summary2Props): JSX.Element | null;

  // You must implement this because the component has data model bindings defined
  abstract validateDataModelBindings(
    baseComponentId: string,
    bindings: IDataModelBindings<'UnstableLikert'>,
    context: DataModelBindingValidationContext,
  ): string[];
}

// Source hash: dbc7014c5106a3399ce59096ca1a37504d3cee84b87dc17436ac43b3689a3cec
