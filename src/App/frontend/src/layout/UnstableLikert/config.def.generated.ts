import { ContainerComponent } from 'src/layout/LayoutComponent';
import type { DataModelBindingValidationContext } from 'src/layout';
import type { IDataModelBindings } from 'src/layout/layout';

export abstract class UnstableLikertDef extends ContainerComponent<'UnstableLikert'> {
  protected readonly type = 'UnstableLikert';

  declare renderSummary?: never;

  declare renderSummary2?: never;

  // You must implement this because the component has data model bindings defined
  abstract validateDataModelBindings(
    baseComponentId: string,
    bindings: IDataModelBindings<'UnstableLikert'>,
    context: DataModelBindingValidationContext,
  ): string[];
}

// Source hash: edb7af049663d4e153da18fc443751b2285f445fe19eb9b65de535c7b11ded20
