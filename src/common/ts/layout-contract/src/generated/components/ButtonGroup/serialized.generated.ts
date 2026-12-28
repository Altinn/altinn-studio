import { ComponentBase, LabeledComponentProps, TRBLabel } from '../../common.generated';

export type CompButtonGroupSerialized = {
  type: 'ButtonGroup';
  children: string[];
  textResourceBindings?: TRBLabel;
  dataModelBindings?: undefined;
} & ComponentBase &
  LabeledComponentProps;

// Source hash: 0fae3e649beceb89c371da473e7b6de4b26f3629422a4151661a3c094385dc2e
