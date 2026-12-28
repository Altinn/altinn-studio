import { ComponentBase, PageValidation } from '../../common.generated';

export type CompNavigationBarSerialized = {
  type: 'NavigationBar';
  compact?: boolean;
  validateOnForward?: PageValidation;
  validateOnBackward?: PageValidation;
  dataModelBindings?: undefined;
  textResourceBindings?: undefined;
} & ComponentBase;

// Source hash: 1c7b8c2e5c702c9acb378b2bb3edab083d0d2c9e138b6a796419018e45385623
