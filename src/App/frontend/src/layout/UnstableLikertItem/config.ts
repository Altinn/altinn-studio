import { CompCategory } from '@app/layout-contract';

import { CG } from 'src/codegen/CG';

/** A question in an UnstableLikert table. It holds only its text; the table draws the row and saves the answer. */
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
}).addTextResource(
  new CG.trb({
    name: 'title',
    title: { en: 'Question', nb: 'Spørsmål' },
    description: { en: 'The question', nb: 'Spørsmålet.' },
  }),
);
