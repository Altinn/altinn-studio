import { useAppBuilder } from '../contexts/AppBuilderContext';
import { usePageEditing } from '../components/PageEditing/PageEditingContext';
import type { LayoutComponent, PageLayout } from '../types';
import { getChildComponents, moveComponent, removeComponent } from '../utils/layoutUtils';
import { addQuestionsToLikert, createQuestions, getQuestionKey } from '../utils/likertUtils';

export type LikertQuestions = {
  questions: LayoutComponent[];
  /** Adds questions last, in one save. The data model is not changed. */
  addQuestions: (texts: string[]) => void;
  /** Removes a question and returns the layout from before, so the removal can be undone. */
  removeQuestion: (questionId: string) => PageLayout;
  restoreLayout: (layout: PageLayout) => void;
  moveQuestion: (questionId: string, offset: number) => void;
};

/**
 * The questions of a Likert table and what the user can do with them. They live in the layout only,
 * so writing, rewording, moving and removing them never changes the data model.
 */
export function useLikertQuestions(likert: LayoutComponent): LikertQuestions {
  const { layouts } = useAppBuilder();
  const { pageName, layout, saveLayout, saveTexts } = usePageEditing();
  const questions = getChildComponents(layout, likert);

  const addQuestions = (texts: string[]): void => {
    const added = createQuestions({
      texts,
      pageName,
      layouts,
      takenKeys: questions.map(getQuestionKey),
    });
    saveTexts(added.texts);
    saveLayout(addQuestionsToLikert(layout, likert.id, added.questions));
  };

  return {
    questions,
    addQuestions,
    removeQuestion: (questionId) => {
      saveLayout(removeComponent(layout, questionId));
      return layout;
    },
    restoreLayout: saveLayout,
    moveQuestion: (questionId, offset) => saveLayout(moveComponent(layout, questionId, offset)),
  };
}
