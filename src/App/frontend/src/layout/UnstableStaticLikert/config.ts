import { CompCategory } from '@app/layout-contract';

import { CG } from 'src/codegen/CG';

/**
 * An early Likert table whose questions are written in the layout, as UnstableStaticLikertItem children. Every
 * table saves to the same list in the data model, and is found in it by its category.
 */
export const Config = new CG.component({
  category: CompCategory.Container,
  availability: 'configurable',
  metadata: {
    name: { nb: 'Likert-skala (ustabil)', en: 'Likert (unstable)' },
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
  .makeSummarizable()
  .addProperty(CG.common('required'))
  .addProperty(CG.common('readOnly'))
  .addTextResource(
    new CG.trb({
      name: 'title',
      title: { en: 'Title', nb: 'Ledetekst' },
      description: { en: 'The title of the table', nb: 'Ledeteksten til tabellen.' },
    }),
  )
  .addTextResource(
    new CG.trb({
      name: 'description',
      title: { en: 'Description', nb: 'Beskrivelse' },
      description: { en: 'The description of the table', nb: 'Beskrivelsen av tabellen.' },
    }),
  )
  .addTextResource(
    new CG.trb({
      name: 'help',
      title: { en: 'Help text', nb: 'Hjelpetekst' },
      description: {
        en: 'Help text shown in a tooltip when clicking the help button',
        nb: 'Hjelpetekst som vises når brukeren klikker på hjelpeknappen.',
      },
    }),
  )
  .addDataModelBinding(
    new CG.obj(
      new CG.prop(
        'group',
        new CG.dataModelBinding()
          .setTitle('List', 'Liste')
          .setDescription(
            'The list every Likert table saves to: [{ category, language, questions: [{ id, text, answer, answerText }] }]',
            'Lista alle Likert-tabeller lagrer i: [{ category, language, questions: [{ id, text, answer, answerText }] }]',
          ),
      ),
    ).exportAs('IDataModelBindingsUnstableStaticLikert'),
  )
  .addProperty(
    new CG.prop(
      'category',
      new CG.str()
        .setTitle('Category', 'Kategori')
        .setDescription(
          'Tells this table apart from the others in the list',
          'Skiller denne tabellen fra de andre i lista.',
        ),
    ),
  )
  .addProperty(
    new CG.prop(
      'options',
      new CG.arr(CG.common('IRawOption'))
        .setTitle('Options', 'Svaralternativer')
        .setDescription('The answers every question has', 'Svarene alle spørsmålene har.'),
    ),
  )
  .addProperty(
    new CG.prop(
      'columns',
      new CG.arr(
        new CG.obj(
          new CG.prop(
            'value',
            new CG.str().setTitle('Value', 'Verdi').setDescription('An option value', 'En svarverdi.'),
          ),
          new CG.prop(
            'divider',
            new CG.enum('before', 'after', 'both')
              .setTitle('Divider', 'Skillelinje')
              .setDescription('Where the column has a divider', 'Hvor kolonnen har en skillelinje.'),
          ),
        ),
      )
        .optional()
        .setTitle('Columns', 'Kolonner')
        .setDescription('Dividers between the option columns', 'Skillelinjer mellom svarkolonnene.'),
    ),
  )
  .addProperty(
    new CG.prop(
      'children',
      new CG.arr(new CG.str())
        .setTitle('Questions', 'Spørsmål')
        .setDescription(
          'The ids of the UnstableStaticLikertItem questions',
          'ID-ene til UnstableStaticLikertItem-spørsmålene.',
        ),
    ),
  );
