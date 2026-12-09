import type { JSX } from 'react';

import { ContainerComponent } from 'src/layout/LayoutComponent';
import type { DataModelBindingValidationContext } from 'src/layout';
import type { IDataModelBindings } from 'src/layout/layout';
import type { SummaryRendererProps } from 'src/layout/LayoutComponent';
import type { Summary2Props } from 'src/layout/Summary2/SummaryComponent2/types';

export abstract class UnstableStaticLikertDef extends ContainerComponent<'UnstableStaticLikert'> {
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

// Source hash: 33d7f4d3f654e41a356690726b77e7838abb01777519974f15b8c3f0ef18f695
