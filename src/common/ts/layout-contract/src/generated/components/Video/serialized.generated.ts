import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export interface IVideo {
  src: VideoSrc;
}

export interface VideoSrc {
  nb?: string;
  nn?: string;
  en?: string;
  [key: string]: string | undefined;
}

export type CompVideoSerialized = {
  type: 'Video';
  textResourceBindings?: { altText?: ExprValToActualOrExpr<ExprVal.String> };
  video?: IVideo;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 50c66622c3eea20bfdba2923dbcfb8f86bafb1fcbe2d29ed194370c4c08aa173
