import { CompCategory } from '@app/layout-contract';

import { CG } from 'src/codegen/CG';
import { ExprVal } from 'src/features/expressions/types';

export const Config = new CG.component({
  category: CompCategory.Presentation,
  availability: 'configurable',
  metadata: {
    name: { nb: 'Tall', en: 'Number' },
    lifecycle: { status: 'stable' },
  },
  capabilities: {
    renderInTable: true,
    renderInButtonGroup: false,
    renderInAccordion: true,
    renderInAccordionGroup: false,
    renderInTabs: true,
    renderInCards: true,
    renderInCardsMedia: false,
  },
})
  .makeSummarizable()
  .addProperty(CG.common('forceShowInSummary'))
  .extendTextResources(CG.common('TRBSummarizable'))
  .extendTextResources(CG.common('TRBLabel'))
  .addTextResource(
    new CG.trb({
      name: 'notANumber',
      title: { en: 'Text when not a number', nb: 'Tekst når verdien ikke er et tall' },
      description: {
        en: 'Text shown instead of the number when the value is NaN (not a number), which dividing by zero in an expression gives. “Not a number” is shown by default.',
        nb: 'Teksten som vises i stedet for tallet når verdien er NaN (ikke et tall), som er resultatet av å dele på null i et uttrykk. «Ikke et tall» vises som standard.',
      },
    }),
  )
  .addProperty(new CG.prop('formatting', CG.common('IFormatting').optional()))
  .addProperty(
    new CG.prop(
      'value',
      new CG.expr(ExprVal.Number)
        .setFallback(NaN)
        .setTitle('Number value', 'Tallverdi')
        .setDescription('The number to display.', 'Tallet som skal vises.'),
    ),
  )
  .addProperty(new CG.prop('direction', new CG.enum('horizontal', 'vertical').optional({ default: 'horizontal' })))
  .addProperty(
    new CG.prop(
      'icon',
      new CG.str()
        .optional()
        .setTitle('Icon', 'Ikon')
        .setDescription(
          'The URL of an icon displayed with the number.',
          'URL-en til et ikon som vises sammen med tallet.',
        )
        .addExample('https://example.com/icon.svg'),
    ),
  )
  .addSummaryOverrides();
