import { ArrayUtils } from '@designer/pure-functions';
import { usePageEditing } from '../components/PageEditing/PageEditingContext';
import type { LayoutComponent } from '../types';
import { setProperty } from '../utils/layoutUtils';
import { createQuestions, getQuestions } from '../utils/likertUtils';
import type { LikertQuestion } from '../utils/likertUtils';

export type LikertQuestions = {
  questions: LikertQuestion[];
  /** Adds questions last, with keys made from their texts. The data model is not changed. */
  addQuestions: (texts: string[]) => void;
  moveQuestion: (index: number, offset: number) => void;
  removeQuestion: (index: number) => void;
  changeKey: (index: number, key: string) => void;
};

/**
 * The questions of a Likert table and what the user can do with them. They are a list in the table,
 * so writing, rewording, moving and removing them never changes the data model.
 */
export function useLikertQuestions(likert: LayoutComponent): LikertQuestions {
  const { pageName, updateComponent, saveTexts } = usePageEditing();
  const questions = getQuestions(likert);
  const saveQuestions = (changed: LikertQuestion[]): void =>
    updateComponent(likert.id, (current) => setProperty(current, 'questions', changed));

  return {
    questions,
    addQuestions: (texts) => {
      const added = createQuestions({
        texts,
        pageName,
        likertId: likert.id,
        takenKeys: questions.map(({ key }) => key),
      });
      saveTexts(added.texts);
      saveQuestions([...questions, ...added.questions]);
    },
    moveQuestion: (index, offset) =>
      saveQuestions(ArrayUtils.moveArrayItem(questions, index, index + offset)),
    removeQuestion: (index) => saveQuestions(ArrayUtils.removeItemByIndex(questions, index)),
    changeKey: (index, key) =>
      saveQuestions(ArrayUtils.replaceByIndex(questions, index, { ...questions[index], key })),
  };
}
