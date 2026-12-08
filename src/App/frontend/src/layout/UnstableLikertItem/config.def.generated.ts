import { PresentationComponent } from 'src/layout/LayoutComponent';

export abstract class UnstableLikertItemDef extends PresentationComponent<'UnstableLikertItem'> {
  protected readonly type = 'UnstableLikertItem';

  declare renderSummary?: never;

  declare renderSummary2?: never;
}

// Source hash: 408c51a7c6be6763267ca84a48b85105cd31dc42a32053dfe29cc96c1e542c00
