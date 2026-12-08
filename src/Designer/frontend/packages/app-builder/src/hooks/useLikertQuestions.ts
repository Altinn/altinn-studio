import { useAppBuilder } from '../contexts/AppBuilderContext';
import { usePageEditing } from '../components/PageEditing/PageEditingContext';
import type { LayoutComponent, PageLayout } from '../types';
import { getChildComponents, moveComponent, removeComponent } from '../utils/layoutUtils';
import {
  addQuestionToLikert,
  createQuestion,
  getQuestionKey,
  LIKERT_ITEM_TYPE,
  suggestQuestionKey,
} from '../utils/likertUtils';
import { generateComponentId } from '../utils/newComponentUtils';

export type LikertQuestions = {
  questions: LayoutComponent[];
  /** Adds one or more questions last, in one save. The data model is not changed. */
  addQuestions: (texts: string[]) => Promise<void>;
  /** Removes a question and returns the layout from before, so the removal can be undone. */
  removeQuestion: (questionId: string) => PageLayout;
  restoreLayout: (layout: PageLayout) => void;
  moveQuestion: (questionId: string, offset: number) => void;
};

/**
 * The questions of a Likert table and what the user can do with them. They live in the layout only,
 * so writing, rewording, moving and removing them never changes the data model. Removing can be
 * undone.
 */
export function useLikertQuestions(likert: LayoutComponent): LikertQuestions {
  const { layouts } = useAppBuilder();
  const { pageName, layout, saveLayout, saveTexts } = usePageEditing();
  const questions = getChildComponents(layout, likert);

  const addQuestions = async (texts: string[]): Promise<void> => {
    if (texts.length === 0) return;
    const takenIds = new Set<string>();
    const takenKeys = questions.map(getQuestionKey);
    let updated = layout;
    const newTexts: Record<string, string> = {};
    texts.forEach((text) => {
      let id: string;
      do {
        id = generateComponentId(LIKERT_ITEM_TYPE, layouts);
      } while (takenIds.has(id));
      takenIds.add(id);
      const titleKey = `${pageName}.${id}.title`;
      newTexts[titleKey] = text;
      const key = suggestQuestionKey(text, takenKeys);
      takenKeys.push(key);
      updated = addQuestionToLikert(updated, likert.id, createQuestion(id, titleKey, key));
    });
    saveTexts(newTexts);
    saveLayout(updated);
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
