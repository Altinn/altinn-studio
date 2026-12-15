import { describe, expect, it } from 'vitest';

import { buildAppMap } from './app-map/app-map.ts';
import type { Facts } from './expressions/facts.ts';
import { fillableComponent, nextButton, submitButton } from './user-actions.ts';

const [set] = buildAppMap({
  metadata: { id: 'ttd/app' },
  layoutSets: [
    {
      id: 'form',
      dataType: 'model',
      tasks: ['Task_1'],
      settings: {},
      layouts: {
        start: {
          data: {
            layout: [
              { id: 'name', type: 'Input', dataModelBindings: { simpleBinding: 'Name' } },
              { id: 'nav', type: 'NavigationButtons', textResourceBindings: { next: 'go' } },
            ],
          },
        },
        literal: {
          data: {
            layout: [
              {
                id: 'nav2',
                type: 'NavigationButtons',
                textResourceBindings: { next: 'Fyll ut melding' },
              },
            ],
          },
        },
        summary: {
          data: {
            layout: [
              { id: 'nameText', type: 'Paragraph', dataModelBindings: { simpleBinding: 'Name' } },
              { id: 'nameAgain', type: 'TextArea', dataModelBindings: { simpleBinding: 'Name' } },
              { id: 'send', type: 'Button' },
            ],
          },
        },
      },
    },
  ],
  textResources: {},
  codeLists: {},
}).layoutSets;

const factsOn = (currentPage: string): Facts => ({
  layout: set.layout,
  currentPage,
  textResources: [{ id: 'go', value: 'Videre' }],
});

describe('user actions', () => {
  it('fills a field in with a component on the current page that can be filled in', () => {
    expect(fillableComponent(set, 'Name', 'summary').id).toBe('nameAgain');
    expect(fillableComponent(set, 'Name', 'start').id).toBe('name');
    expect(() => fillableComponent(set, 'Age', 'start')).toThrow(
      'No component that can be filled is bound to Age',
    );
  });

  it('finds the Next button with the text the app gives it, and the submit button', () => {
    expect(nextButton(set, factsOn('start'))).toMatchObject({
      component: { id: 'nav' },
      text: 'Videre',
    });
    expect(nextButton(set, factsOn('literal')).text).toBe('Fyll ut melding');
    expect(submitButton(set, factsOn('summary')).id).toBe('send');
    expect(() => submitButton(set, factsOn('start'))).toThrow(
      'Page start has no Button or ActionButton',
    );
  });
});
