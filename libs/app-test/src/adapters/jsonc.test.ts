import { expect, it } from 'vitest';

import { parseJsonWithComments } from './jsonc.ts';

it('ignores comments and trailing commas outside strings', () => {
  const text =
    '{\n  // a comment\n  "url": "http://x//y", /* block */\n  "list": [1, 2,],\n  "text": "a,]",\n}';
  expect(parseJsonWithComments(text)).toEqual({ url: 'http://x//y', list: [1, 2], text: 'a,]' });
});
