/** One table's element in the list every UnstableLikert saves to. */
export type LikertEntry = {
  category?: string;
  language?: string;
  questions?: LikertAnswer[];
};

export type LikertAnswer = {
  id?: string;
  text?: string;
  answer?: string;
  answerText?: string;
};

/** The index of the table's element in the list, or -1 if it has none yet. */
export function findEntryIndex(list: unknown, category: string | undefined): number {
  return Array.isArray(list) ? list.findIndex((entry: LikertEntry | null) => entry?.category === category) : -1;
}

/** The table's answers, by question id. */
export function getAnswers(list: unknown, category: string | undefined): Record<string, string> {
  const index = findEntryIndex(list, category);
  const questions = index === -1 ? [] : ((list as LikertEntry[])[index].questions ?? []);
  return Object.fromEntries(questions.filter((q) => q?.id && q.answer).map((q) => [q.id, q.answer]));
}
