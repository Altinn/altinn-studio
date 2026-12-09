import { CompCategory } from '@app/layout-contract';

import { CG } from 'src/codegen/CG';

/** A question in an UnstableStaticLikert table: its text and its key. The table draws the row and saves the answer. */
export const Config = new CG.component({
  category: CompCategory.Presentation,
  availability: 'configurable',
  metadata: {
    name: { nb: 'Likert-spørsmål (ustabil)', en: 'Likert question (unstable)' },
    lifecycle: { status: 'beta' },
  },
  capabilities: {
    renderInTable: false,
    renderInButtonGroup: false,
    renderInAccordion: false,
    renderInAccordionGroup: false,
    renderInCards: false,
    renderInCardsMedia: false,
    renderInTabs: false,
  },
})
  .addTextResource(
    new CG.trb({
      name: 'title',
      title: { en: 'Question', nb: 'Spørsmål' },
      description: { en: 'The question', nb: 'Spørsmålet.' },
    }),
  )
  .addProperty(
    new CG.prop(
      'key',
      new CG.str()
        .setTitle('Key', 'Nøkkel')
        .setDescription(
          'Identifies the question in the saved data, also when its text is reworded. Unique in the table.',
          'Kjenner igjen spørsmålet i dataene som lagres, også når teksten skrives om. Unik i tabellen.',
        ),
    ),
  );
