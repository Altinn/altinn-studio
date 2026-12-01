import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export interface AudioSrc {
  nb?: string;
  nn?: string;
  en?: string;
  [key: string]: string | undefined;
}

export interface IAudio {
  src: AudioSrc;
}

export type CompAudioSerialized = {
  type: 'Audio';
  textResourceBindings?: { altText?: ExprValToActualOrExpr<ExprVal.String> };
  audio?: IAudio;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 71d7962e14b30edbaeb984cd7fa756d0ec2a3de0da4ca09703b67c518da3812e
