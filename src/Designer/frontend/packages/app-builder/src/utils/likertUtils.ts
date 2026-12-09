import type { JsonSchema } from 'app-shared/types/JsonSchema';
import {
  EDITOR_LANGUAGE,
  UNSTABLE_STATIC_LIKERT_ITEM_TYPE,
  UNSTABLE_STATIC_LIKERT_TYPE,
} from '../constants';
import type { LayoutComponent, PageLayout, PageLayouts, TextsById } from '../types';
import { findComponent, getChildComponents, insertComponent, withComponents } from './layoutUtils';
import type { Placement } from './layoutUtils';
import { generateComponentId } from './newComponentUtils';

/**
 * A Likert table whose questions are written in the layout, as UnstableStaticLikertItem children. Required
 * is set on the table and applies to every question. The answers are saved in one list that every
 * table shares; see LIKERT_MODEL_FIELD.
 */
export function isUnstableStaticLikert(component: Pick<LayoutComponent, 'type'>): boolean {
  return component.type === UNSTABLE_STATIC_LIKERT_TYPE;
}

type Language = 'nb' | 'nn' | 'en';

const editorLanguage = EDITOR_LANGUAGE as Language;

/** The ready-made scales, in every language the builder can add to an app. */
const readyMadeScales: Record<'agree' | 'satisfied', Record<Language, string[]>> = {
  agree: {
    nb: ['Helt enig', 'Enig', 'Nøytral', 'Uenig', 'Helt uenig'],
    nn: ['Heilt einig', 'Einig', 'Nøytral', 'Ueinig', 'Heilt ueinig'],
    en: ['Strongly agree', 'Agree', 'Neutral', 'Disagree', 'Strongly disagree'],
  },
  satisfied: {
    nb: ['Svært fornøyd', 'Fornøyd', 'Nøytral', 'Misfornøyd', 'Svært misfornøyd'],
    nn: ['Svært nøgd', 'Nøgd', 'Nøytral', 'Misnøgd', 'Svært misnøgd'],
    en: ['Very satisfied', 'Satisfied', 'Neutral', 'Dissatisfied', 'Very dissatisfied'],
  },
};

const dontKnowTexts: Record<Language, string> = {
  nb: 'Vet ikke',
  nn: 'Veit ikkje',
  en: "Don't know",
};

/** "Don't know" is not a number, so a receiver that averages the answers cannot count it in. */
export const DONT_KNOW_VALUE = 'dontKnow';

/** The scale and "Don't know" are one choice, since people pick them together. */
export const scaleChoices = [
  { id: 'agree-dk', scale: 'agree', dontKnow: true },
  { id: 'agree', scale: 'agree', dontKnow: false },
  { id: 'satisfied-dk', scale: 'satisfied', dontKnow: true },
  { id: 'satisfied', scale: 'satisfied', dontKnow: false },
  { id: 'own', scale: 'own', dontKnow: false },
] as const;

export type ScaleChoiceId = (typeof scaleChoices)[number]['id'];

const getScaleChoice = (choiceId: ScaleChoiceId) =>
  scaleChoices.find(({ id }) => id === choiceId) ?? scaleChoices[0];

/** The option texts of a scale, with "Don't know" last if chosen. Own options are the user's own words. */
export function getScaleTexts(
  choiceId: ScaleChoiceId,
  language: Language = editorLanguage,
  ownOptions: string[] = [],
): string[] {
  const { scale, dontKnow } = getScaleChoice(choiceId);
  if (scale === 'own') return ownOptions;
  return [...readyMadeScales[scale][language], ...(dontKnow ? [dontKnowTexts[language]] : [])];
}

/** The ready-made choice whose texts the options have, or 'own' if they match none. */
export function findScaleChoice(optionTexts: string[]): ScaleChoiceId {
  const hasTexts = (id: ScaleChoiceId): boolean =>
    getScaleTexts(id).join('\n') === optionTexts.join('\n');
  return scaleChoices.find(({ id, scale }) => scale !== 'own' && hasTexts(id))?.id ?? 'own';
}

export type Scale = {
  options: { value: string; label: string }[];
  columns?: { value: string; divider: 'before' }[];
  /** The option texts by language. Own options are only in the edited language. */
  texts: Partial<Record<Language, TextsById>>;
};

/** The options of a scale, numbered from 1 with "Don't know" last, and their texts. */
export function buildScale(
  choiceId: ScaleChoiceId,
  textKeyForOption: (number: number) => string,
  ownOptions: string[] = [],
): Scale {
  const { scale, dontKnow } = getScaleChoice(choiceId);
  const count = getScaleTexts(choiceId, editorLanguage, ownOptions).length;
  const languages: Language[] = scale === 'own' ? [editorLanguage] : ['nb', 'nn', 'en'];
  return {
    options: Array.from({ length: count }, (_, index) => ({
      value: dontKnow && index === count - 1 ? DONT_KNOW_VALUE : `${index + 1}`,
      label: textKeyForOption(index + 1),
    })),
    // A line before "Don't know" sets it apart from the scale.
    columns: dontKnow ? [{ value: DONT_KNOW_VALUE, divider: 'before' }] : undefined,
    texts: Object.fromEntries(
      languages.map((language) => [
        language,
        Object.fromEntries(
          getScaleTexts(choiceId, language, ownOptions).map((text, index) => [
            textKeyForOption(index + 1),
            text,
          ]),
        ),
      ]),
    ),
  };
}

/** Whether the table shows a line before the column of this option. */
export function hasDividerBefore(likert: LayoutComponent, optionValue: unknown): boolean {
  const columns: { value: unknown; divider?: string }[] = Array.isArray(likert.columns)
    ? likert.columns
    : [];
  return columns.some(
    ({ value, divider }) => divider === 'before' && String(value) === String(optionValue),
  );
}

/** The lines of a text, without list numbers or bullets, so pasted lists give one item per line. */
export function toLines(text: string): string[] {
  return text
    .split(/\r?\n/)
    .map((line) => line.replace(/^\s*(\d+[.)]|[-•*–])\s*/, '').trim())
    .filter(Boolean);
}

/**
 * Every Likert table saves to the same list in the data model, so the model never depends on what
 * the tables ask. The list is added once, the first time a table is added, and is not changed when
 * questions are written, reworded, moved or removed. Its values are filled in when the form is
 * filled in: one element per table, found by its category, with the language the user filled in,
 * and each question's key (saved as id), text and answer.
 */
export const LIKERT_MODEL_FIELD = 'likert';

const likertDefinitions: Record<string, JsonSchema> = {
  Likert: {
    type: 'object',
    properties: {
      category: { type: 'string' },
      language: { type: 'string' },
      questions: { type: 'array', items: { $ref: '#/$defs/LikertQuestion' } },
    },
  } as JsonSchema,
  LikertQuestion: {
    type: 'object',
    properties: {
      id: { type: 'string' },
      text: { type: 'string' },
      answer: { type: 'string' },
      answerText: { type: 'string' },
    },
  } as JsonSchema,
};

export function hasLikertModel(schema: JsonSchema | undefined): boolean {
  return Boolean(schema?.properties?.[LIKERT_MODEL_FIELD]);
}

/** The schema with the list and its two types, or the schema as it is if it has them. */
export function withLikertModel(schema: JsonSchema): JsonSchema {
  if (hasLikertModel(schema)) return schema;
  return {
    ...schema,
    properties: {
      ...(schema.properties ?? {}),
      [LIKERT_MODEL_FIELD]: { type: 'array', items: { $ref: '#/$defs/Likert' } },
    },
    $defs: { ...(schema.$defs ?? {}), ...likertDefinitions },
  };
}

/** What the receiver gets for the table, with its first two questions answered with the first option. */
export function getReceiverExample(
  category: string,
  questions: { key: string; text: string }[],
  firstOption: { value: string; text: string } = { value: '1', text: '' },
): Record<string, unknown> {
  return {
    [LIKERT_MODEL_FIELD]: [
      {
        category,
        language: EDITOR_LANGUAGE,
        questions: questions.slice(0, 2).map(({ key, text }) => ({
          id: key,
          text,
          answer: firstOption.value,
          answerText: firstOption.text,
        })),
      },
    ],
  };
}

export function getCategory(likert: LayoutComponent): string {
  return typeof likert.category === 'string' ? likert.category : '';
}

export function getQuestionKey(question: LayoutComponent): string {
  return typeof question.key === 'string' ? question.key : '';
}

/** The categories of every Likert table in the app, which must differ to tell the tables apart. */
export function getLikertCategories(layouts: PageLayouts): string[] {
  return Object.values(layouts)
    .flatMap((layout) => layout?.data?.layout ?? [])
    .filter(isUnstableStaticLikert)
    .map(getCategory)
    .filter(Boolean);
}

/** A category from the heading, in lower case with hyphens, and a number if it is taken. */
export function suggestCategory(title: string, taken: string[]): string {
  return toSlug(title, taken, 'skala');
}

const letterReplacements: Record<string, string> = { æ: 'ae', ø: 'o', å: 'a' };

/** The first five words of a text in lower case with hyphens, and a number if the slug is taken. */
function toSlug(text: string, taken: string[], fallback: string): string {
  const base =
    text
      .toLowerCase()
      .replace(/[æøå]/g, (letter) => letterReplacements[letter])
      .normalize('NFD')
      .replace(/[̀-ͯ]/g, '')
      .split(/[^a-z0-9]+/)
      .filter(Boolean)
      .slice(0, 5)
      .join('-') || fallback;
  let slug = base;
  for (let number = 2; taken.includes(slug); number++) slug = `${base}-${number}`;
  return slug;
}

const textKeyFor = (pageName: string, componentId: string, name: string): string =>
  `${pageName}.${componentId}.${name}`;

export type NewQuestionsArgs = {
  texts: string[];
  pageName: string;
  layouts: PageLayouts;
  /** Keys the table already has, which the new questions' keys must differ from. */
  takenKeys?: string[];
  /** Ids given to other new components, which the new questions' ids must differ from. */
  takenIds?: string[];
};

/**
 * Question rows with their texts. A question has no field of its own: the table saves its key,
 * text and answer in the list. The key is made from the text, so the receiver can read it, and it
 * stays when the text is reworded, so the receiver can follow the question over time.
 */
export function createQuestions({
  texts,
  pageName,
  layouts,
  takenKeys = [],
  takenIds = [],
}: NewQuestionsArgs): { questions: LayoutComponent[]; texts: TextsById } {
  const ids = new Set(takenIds);
  const keys = [...takenKeys];
  const questionTexts: TextsById = {};
  const questions = texts.map((text): LayoutComponent => {
    let id: string;
    do id = generateComponentId(UNSTABLE_STATIC_LIKERT_ITEM_TYPE, layouts);
    while (ids.has(id));
    ids.add(id);
    const key = toSlug(text, keys, 'sporsmal');
    keys.push(key);
    const titleKey = textKeyFor(pageName, id, 'title');
    questionTexts[titleKey] = text;
    return {
      id,
      type: UNSTABLE_STATIC_LIKERT_ITEM_TYPE,
      key,
      textResourceBindings: { title: titleKey },
    };
  });
  return { questions, texts: questionTexts };
}

/** What the user fills in to add a Likert table. */
export type NewLikertValues = {
  title: string;
  scaleChoice: ScaleChoiceId;
  /** The options the user wrote, used when the scale is their own. */
  ownOptions: string[];
  questions: string[];
};

export type NewLikert = {
  likert: LayoutComponent;
  questions: LayoutComponent[];
  /** Texts in the edited language. */
  texts: TextsById;
  /** Texts in other languages, for the ready-made scales. */
  translations: Partial<Record<Language, TextsById>>;
};

export type CreateLikertArgs = {
  values: NewLikertValues;
  pageName: string;
  layouts: PageLayouts;
  dataType?: string;
};

/** Creates the table, a question row per question and their texts. The data model is not touched. */
export function createLikert({ values, pageName, layouts, dataType }: CreateLikertArgs): NewLikert {
  const id = generateComponentId(UNSTABLE_STATIC_LIKERT_TYPE, layouts);
  const titleKey = textKeyFor(pageName, id, 'title');
  const scale = buildScale(
    values.scaleChoice,
    (number) => textKeyFor(pageName, id, `option${number}`),
    values.ownOptions,
  );
  const { [editorLanguage]: scaleTexts, ...translations } = scale.texts;
  const { questions, texts: questionTexts } = createQuestions({
    texts: values.questions,
    pageName,
    layouts,
    takenIds: [id],
  });
  const likert: LayoutComponent = {
    id,
    type: UNSTABLE_STATIC_LIKERT_TYPE,
    category: suggestCategory(values.title, getLikertCategories(layouts)),
    required: true,
    textResourceBindings: { title: titleKey },
    options: scale.options,
    ...(scale.columns && { columns: scale.columns }),
    ...(dataType && {
      dataModelBindings: {
        group: { field: LIKERT_MODEL_FIELD, dataType },
      } as unknown as LayoutComponent['dataModelBindings'],
    }),
    children: questions.map((question) => question.id),
  };
  return {
    likert,
    questions,
    texts: { [titleKey]: values.title, ...scaleTexts, ...questionTexts },
    translations,
  };
}

/** Inserts the table where the user chose, and its questions right after it in the file. */
export function insertLikert(
  layout: PageLayout,
  likert: LayoutComponent,
  questions: LayoutComponent[],
  placement: Placement,
  fixedIds: Set<string>,
): PageLayout {
  const withLikert = insertComponent(layout, likert, placement, fixedIds);
  const components = [...withLikert.data.layout];
  const likertIndex = components.findIndex(({ id }) => id === likert.id);
  components.splice(likertIndex + 1, 0, ...questions);
  return withComponents(withLikert, components);
}

/** Adds questions last in the table, right after its last question in the file. */
export function addQuestionsToLikert(
  layout: PageLayout,
  likertId: string,
  questions: LayoutComponent[],
): PageLayout {
  const likert = findComponent(layout, likertId);
  if (!likert) return layout;
  const lastId = getChildComponents(layout, likert).at(-1)?.id ?? likertId;
  const components = [...layout.data.layout];
  components.splice(components.findIndex(({ id }) => id === lastId) + 1, 0, ...questions);
  const questionIds = questions.map((question) => question.id);
  return withComponents(
    layout,
    components.map((component) =>
      component.id === likertId
        ? { ...component, children: [...(component.children ?? []), ...questionIds] }
        : component,
    ),
  );
}
