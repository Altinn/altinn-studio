import { describe, expect, it } from 'vitest';
import type { JsonSchema } from 'app-shared/types/JsonSchema';
import type { LayoutComponent, PageLayout, PageLayouts } from '../types';
import {
  addQuestionsToLikert,
  buildScale,
  createLikert,
  createQuestions,
  DONT_KNOW_VALUE,
  findScaleChoice,
  getScaleTexts,
  LIKERT_MODEL_FIELD,
  suggestCategory,
  toLines,
  withLikertModel,
} from './likertUtils';
import type { NewLikertValues } from './likertUtils';

const layoutsWith = (categories: string[]): PageLayouts =>
  ({
    side1: {
      data: {
        layout: categories.map((category, i) => ({
          id: `t${i}`,
          type: 'UnstableStaticLikert',
          category,
        })),
      },
    },
  }) as unknown as PageLayouts;

const values: NewLikertValues = {
  title: 'Tilfredshet',
  scaleChoice: 'agree-dk',
  ownOptions: [],
  questions: ['Lett å forstå', 'Fikk svar'],
};

describe('withLikertModel', () => {
  const schema: JsonSchema = { type: 'object', properties: { navn: { type: 'string' } } };

  it('adds the shared list and its types, and keeps the fields already there', () => {
    const result = withLikertModel(schema);
    expect(Object.keys(result.properties ?? {})).toEqual(['navn', LIKERT_MODEL_FIELD]);
    expect(Object.keys(result.$defs ?? {})).toEqual(['Likert', 'LikertQuestion']);
  });

  it('leaves a schema that has the list as it is', () => {
    const once = withLikertModel(schema);
    expect(withLikertModel(once)).toBe(once);
  });
});

describe('suggestCategory', () => {
  it('makes a category of the first five words of the heading', () => {
    expect(suggestCategory('Hvor fornøyd er du med tjenesten?', [])).toBe('hvor-fornoyd-er-du-med');
  });

  it('adds a number when the category is taken', () => {
    expect(suggestCategory('Tilfredshet', ['tilfredshet', 'tilfredshet-2'])).toBe('tilfredshet-3');
  });

  it('has a fallback for a heading without letters', () => {
    expect(suggestCategory('???', [])).toBe('skala');
  });
});

describe('scales', () => {
  it('finds the ready-made scale whose texts the options have, or own', () => {
    expect(findScaleChoice(getScaleTexts('satisfied'))).toBe('satisfied');
    expect(findScaleChoice(['Ja', 'Nei'])).toBe('own');
  });

  it('numbers the options from 1 and gives "Don\'t know" a value that is not a number', () => {
    const scale = buildScale('agree-dk', (number) => `option${number}`);
    expect(scale.options.map(({ value }) => value)).toEqual([
      '1',
      '2',
      '3',
      '4',
      '5',
      DONT_KNOW_VALUE,
    ]);
    expect(scale.columns).toEqual([{ value: DONT_KNOW_VALUE, divider: 'before' }]);
  });

  it('translates a ready-made scale, but keeps own options in the edited language only', () => {
    expect(Object.keys(buildScale('agree', String).texts)).toEqual(['nb', 'nn', 'en']);
    expect(buildScale('own', String, ['Ja', 'Nei']).texts).toEqual({ nb: { 1: 'Ja', 2: 'Nei' } });
  });
});

describe('toLines', () => {
  it('gives one line per item of a pasted list, without numbers and bullets', () => {
    expect(toLines('1. Første\n- Andre\r\n\n• Tredje')).toEqual(['Første', 'Andre', 'Tredje']);
  });
});

describe('createQuestions', () => {
  it('gives each question a key made from its text, unique in the table', () => {
    const { questions } = createQuestions({
      texts: ['Fikk svar', 'Fikk svar'],
      pageName: 'side1',
      layouts: layoutsWith([]),
      takenKeys: ['fikk-svar'],
    });
    expect(questions.map(({ key }) => key)).toEqual(['fikk-svar-2', 'fikk-svar-3']);
  });
});

describe('createLikert', () => {
  it('binds the table to the shared list and names it by a free category', () => {
    const { likert } = createLikert({
      values,
      pageName: 'side1',
      layouts: layoutsWith(['tilfredshet']),
      dataType: 'model',
    });
    expect(likert.category).toBe('tilfredshet-2');
    expect(likert.dataModelBindings).toEqual({
      group: { field: LIKERT_MODEL_FIELD, dataType: 'model' },
    });
  });

  it('makes the table required, not each question, and gives the questions no fields', () => {
    const { likert, questions } = createLikert({
      values,
      pageName: 'side1',
      layouts: layoutsWith([]),
    });
    expect(likert.required).toBe(true);
    expect(likert.children).toEqual(questions.map(({ id }) => id));
    expect(
      questions.map(({ required, dataModelBindings }) => [required, dataModelBindings]),
    ).toEqual([
      [undefined, undefined],
      [undefined, undefined],
    ]);
  });

  it('has the scale texts in the edited language and the translations apart', () => {
    const { texts, translations } = createLikert({
      values,
      pageName: 'side1',
      layouts: layoutsWith([]),
    });
    expect(Object.values(texts)).toContain('Helt enig');
    expect(Object.keys(translations)).toEqual(['nn', 'en']);
  });
});

describe('addQuestionsToLikert', () => {
  it('adds the questions after the last question, and to the table', () => {
    const layout = {
      data: {
        layout: [
          { id: 'likert', type: 'UnstableStaticLikert', children: ['q1'] },
          { id: 'q1', type: 'UnstableStaticLikertItem' },
          { id: 'after', type: 'Paragraph' },
        ],
      },
    } as unknown as PageLayout;
    const result = addQuestionsToLikert(layout, 'likert', [
      { id: 'q2', type: 'UnstableStaticLikertItem' } as unknown as LayoutComponent,
    ]);
    expect(result.data.layout.map(({ id }) => id)).toEqual(['likert', 'q1', 'q2', 'after']);
    expect(result.data.layout[0].children).toEqual(['q1', 'q2']);
  });
});
