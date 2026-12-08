import { ALTINN_ROW_ID } from 'src/features/formData/types';

/** One table's element in the list every UnstableLikert saves to. */
export type LikertEntry = {
  category?: string;
  language?: string;
  questions?: Partial<LikertAnswer>[];
};

/** A question as the receiver gets it: its key as id, and its text and answer as the user saw them. */
export type LikertAnswer = {
  id: string;
  text: string;
  answer: string;
  answerText: string;
};

/** The index of the table's element in the list, or -1 if it has none yet. */
function findEntryIndex(list: unknown, category: string): number {
  return Array.isArray(list) ? list.findIndex((entry: LikertEntry | null) => entry?.category === category) : -1;
}

/** The table's answers, by question key. */
export function getAnswers(list: unknown, category: string): Record<string, string> {
  const index = findEntryIndex(list, category);
  const questions = index === -1 ? [] : ((list as LikertEntry[])[index].questions ?? []);
  return Object.fromEntries(questions.filter((q) => q?.id && q.answer).map((q) => [q.id, q.answer]));
}

export function isEveryQuestionAnswered(list: unknown, category: string, questionKeys: string[]): boolean {
  const answers = getAnswers(list, category);
  return questionKeys.every((key) => answers[key]);
}

type GetAnswerWritesArgs = {
  list: unknown;
  /** The field of the list in the data model. */
  field: string;
  category: string;
  language: string;
  answer: LikertAnswer;
  newRowId: () => string;
};

export type AnswerWrites = {
  /** A row to add last in a list. */
  append?: { field: string; value: object };
  /** Values to set, in one save. */
  set: { field: string; value: string }[];
};

/**
 * How to save an answer: as a new element for the table, as a new question in the table's element,
 * or as new values for a question it has. The language is the one the answer was given in. New rows
 * get their row id here, as other lists in the form do, so the form can match them to the saved data.
 */
export function getAnswerWrites({
  list,
  field,
  category,
  language,
  answer,
  newRowId,
}: GetAnswerWritesArgs): AnswerWrites {
  const entryIndex = findEntryIndex(list, category);
  const row = { [ALTINN_ROW_ID]: newRowId(), ...answer };
  if (entryIndex === -1) {
    return { append: { field, value: { [ALTINN_ROW_ID]: newRowId(), category, language, questions: [row] } }, set: [] };
  }
  const entry = `${field}[${entryIndex}]`;
  const languageWrite = { field: `${entry}.language`, value: language };
  const questions = (list as LikertEntry[])[entryIndex].questions ?? [];
  const questionIndex = questions.findIndex((question) => question?.id === answer.id);
  if (questionIndex === -1) {
    return { append: { field: `${entry}.questions`, value: row }, set: [languageWrite] };
  }
  const answerWrites = Object.entries(answer).map(([key, value]) => ({
    field: `${entry}.questions[${questionIndex}].${key}`,
    value,
  }));
  return { set: [languageWrite, ...answerWrites] };
}
