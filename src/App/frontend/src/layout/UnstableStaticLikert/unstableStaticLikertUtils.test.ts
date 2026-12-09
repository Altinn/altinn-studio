import { findAnswer, isEveryQuestionAnswered } from 'src/layout/UnstableStaticLikert/unstableStaticLikertUtils';

const list = [
  { category: 'annen', questions: [{ id: 'lett', answer: '5' }] },
  { category: 'tilfredshet', questions: [{ id: 'lett', answer: '1' }] },
];

describe('findAnswer', () => {
  it('finds the table by its category and the question by its key', () => {
    expect(findAnswer(list, 'tilfredshet', 'lett')).toEqual({ tableIndex: 1, questionIndex: 0 });
  });

  it('gives -1 for a question or a table that is not saved yet', () => {
    expect(findAnswer(list, 'tilfredshet', 'svar')).toEqual({ tableIndex: 1, questionIndex: -1 });
    expect(findAnswer(undefined, 'tilfredshet', 'lett')).toEqual({ tableIndex: -1, questionIndex: -1 });
  });
});

describe('isEveryQuestionAnswered', () => {
  it('is true only when every question of the table has an answer', () => {
    expect(isEveryQuestionAnswered(list, 'tilfredshet', ['lett'])).toBe(true);
    expect(isEveryQuestionAnswered(list, 'tilfredshet', ['lett', 'svar'])).toBe(false);
  });
});
