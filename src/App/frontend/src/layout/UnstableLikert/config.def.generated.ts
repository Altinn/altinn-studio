import type { JSX } from 'react';

import { ContainerComponent } from 'src/layout/LayoutComponent';
import type { DataModelBindingValidationContext } from 'src/layout';
import type { IDataModelBindings } from 'src/layout/layout';
import type { SummaryRendererProps } from 'src/layout/LayoutComponent';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

export abstract class UnstableLikertDef extends ContainerComponent<'UnstableLikert'> {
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

// Source hash: c45286bc62df495a20af241f6fcda5d9d022be2305db6a3aaa2296048d9f0eaf
