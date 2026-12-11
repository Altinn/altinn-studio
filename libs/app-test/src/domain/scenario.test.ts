import { describe, expect, it } from 'vitest';

import { parseScenario } from './scenario.ts';

describe('parseScenario', () => {
  it('reads a test and names it after its file when it has no name', () => {
    const steps = [
      { page: 'start', fill: { 'Person.Name': 'Ola' }, visible: ['Person.Age'], next: true },
    ];
    expect(parseScenario({ party: 'person', steps }, 'start.json', 'start')).toEqual({
      name: 'start',
      party: 'person',
      steps,
    });
  });

  it('lists every problem in the test at once', () => {
    const read = () =>
      parseScenario(
        {
          steps: [
            { pages: 'start', fill: { Name: {} } },
            { next: true, submit: true },
          ],
        },
        'bad.json',
        'bad',
      );
    expect(read).toThrow(
      [
        'bad.json is not a valid test:',
        '- steps[0] has pages, which a step cannot have. It can have page, fill, visible, hidden, components, saved, next, submit',
        '- steps[0].fill must be fields and values',
        '- steps[1] has both next and submit. Put them in two steps',
      ].join('\n'),
    );
  });

  it('needs at least one step', () => {
    expect(() => parseScenario({ name: 'empty', steps: [] }, 'empty.json', 'empty')).toThrow(
      'steps must be a list with at least one step',
    );
  });
});
