import { getAnswerWrites, isEveryQuestionAnswered } from 'src/layout/UnstableLikert/unstableLikertUtils';
import type { LikertAnswer } from 'src/layout/UnstableLikert/unstableLikertUtils';

const list = [
  { category: 'annen', questions: [{ id: 'lett', answer: '5' }] },
  { category: 'tilfredshet', questions: [{ id: 'lett', answer: '1' }] },
];

const answer: LikertAnswer = { id: 'svar', text: 'Fikk svar', answer: 'dontKnow', answerText: 'Vet ikke' };

const writeArgs = { field: 'likert', category: 'tilfredshet', language: 'nb', newRowId: () => 'row' };

describe('isEveryQuestionAnswered', () => {
  it('is true only when every question of the table has an answer', () => {
    expect(isEveryQuestionAnswered(list, 'tilfredshet', ['lett'])).toBe(true);
    expect(isEveryQuestionAnswered(list, 'tilfredshet', ['lett', 'svar'])).toBe(false);
    expect(isEveryQuestionAnswered(undefined, 'tilfredshet', ['lett'])).toBe(false);
  });
});

describe('getAnswerWrites', () => {
  it('adds an element for a table the list does not have', () => {
    expect(getAnswerWrites({ ...writeArgs, list: [], answer })).toEqual({
      append: {
        field: 'likert',
        value: {
          altinnRowId: 'row',
          category: 'tilfredshet',
          language: 'nb',
          questions: [{ altinnRowId: 'row', ...answer }],
        },
      },
      set: [],
    });
  });

  it("adds a question to the table's element, and updates its language", () => {
    expect(getAnswerWrites({ ...writeArgs, list, answer })).toEqual({
      append: { field: 'likert[1].questions', value: { altinnRowId: 'row', ...answer } },
      set: [{ field: 'likert[1].language', value: 'nb' }],
    });
  });

  it('sets the values of a question the table has', () => {
    const { append, set } = getAnswerWrites({ ...writeArgs, list, answer: { ...answer, id: 'lett' } });
    expect(append).toBeUndefined();
    expect(set).toContainEqual({ field: 'likert[1].questions[0].answer', value: 'dontKnow' });
  });
});
