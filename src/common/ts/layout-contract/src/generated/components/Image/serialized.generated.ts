import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type GridJustification =
  'flex-start' | 'center' | 'flex-end' | 'space-between' | 'space-around' | 'space-evenly';

export interface IImage {
  src: IImageSrc;
  width: string;
  align: GridJustification;
}

export interface IImageSrc {
  nb?: string;
  nn?: string;
  en?: string;
  [key: string]: string | undefined;
}

export type CompImageSerialized = {
  type: 'Image';
  textResourceBindings?: {
    altTextImg?: ExprValToActualOrExpr<ExprVal.String>;
    help?: ExprValToActualOrExpr<ExprVal.String>;
  };
  image?: IImage;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: c6145b753fcb74b96fa94b0542ec84b31f92913345b6b42a5ad179b8ae079fe2
