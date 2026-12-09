/** A table in the list every UnstableStaticLikert saves to. The table is found by its category. */
export type SavedTable = {
  category?: string;
  language?: string;
  questions?: Partial<SavedQuestion>[];
};

/** A question as the receiver gets it: its key as id, and its text and answer as the user saw them. */
export type SavedQuestion = {
  id: string;
  text: string;
  answer: string;
  answerText: string;
};

/** Where an answer is in the list. An index is -1 when the table or the question is not saved yet. */
export type AnswerPlace = {
  tableIndex: number;
  questionIndex: number;
};

export function findAnswer(list: unknown, category: string, questionKey: string): AnswerPlace {
  const tables = toTables(list);
  const tableIndex = tables.findIndex((table) => table?.category === category);
  const questions = tableIndex === -1 ? [] : (tables[tableIndex].questions ?? []);
  const questionIndex = questions.findIndex((question) => question?.id === questionKey);
  return { tableIndex, questionIndex };
}

/** The table's answers, by question key. */
export function getAnswers(list: unknown, category: string): Record<string, string> {
  const table = toTables(list).find((saved) => saved?.category === category);
  const answered = (table?.questions ?? []).filter((question) => question?.id && question.answer);
  return Object.fromEntries(answered.map((question) => [question.id, question.answer]));
}

export function isEveryQuestionAnswered(list: unknown, category: string, questionKeys: string[]): boolean {
  const answers = getAnswers(list, category);
  return questionKeys.every((key) => answers[key]);
}

function toTables(list: unknown): SavedTable[] {
  return Array.isArray(list) ? list : [];
}
