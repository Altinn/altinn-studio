import { FormStore } from 'src/features/form/FormContext';
import { useComponentConfig } from 'src/utils/layout/hooks';

export type LikertQuestion = {
  /** The id of the question's component. */
  id: string;
  /** The key the answer is saved under. */
  key: string;
  /** The text key of the question. */
  title: string;
};

/** The table's questions, in order. */
export function useLikertQuestions(baseComponentId: string): LikertQuestion[] {
  const layoutLookups = FormStore.bootstrap.useLayoutLookups();
  return useComponentConfig(baseComponentId, 'UnstableStaticLikert').children.map((id) => {
    const question = layoutLookups.getComponent(id, 'UnstableStaticLikertItem');
    const title = question.textResourceBindings?.title;
    return { id, key: question.key, title: typeof title === 'string' ? title : '' };
  });
}
