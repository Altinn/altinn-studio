import type { Implementation } from '../evaluate.ts';
import { appStateFunctions } from './app-state.ts';
import { collectionFunctions } from './collections.ts';
import { logicFunctions } from './logic.ts';
import { mathFunctions } from './math.ts';
import { stringFunctions } from './strings.ts';

export const implementations: Record<string, Implementation> = {
  ...logicFunctions,
  ...mathFunctions,
  ...stringFunctions,
  ...collectionFunctions,
  ...appStateFunctions,
};
