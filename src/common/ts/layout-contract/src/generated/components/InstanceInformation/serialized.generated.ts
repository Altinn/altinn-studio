import { ComponentBase, LabeledComponentProps, TRBLabel } from '../../common.generated';

export type CompInstanceInformationSerialized = {
  type: 'InstanceInformation';
  elements?: {
    dateSent?: boolean;
    sender?: boolean;
    receiver?: boolean;
    referenceNumber?: boolean;
  };
  textResourceBindings?: TRBLabel;
  dataModelBindings?: undefined;
} & ComponentBase &
  LabeledComponentProps;

// Source hash: 6a6263f4598dfda39af273351c4716dffdef51eca1a6722988b9606842124eb1
