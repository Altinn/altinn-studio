import { ExprVal, ExprValToActualOrExpr } from '../../../expression-types';
import { ComponentBase } from '../../common.generated';

export type CompAttachmentListSerialized = {
  type: 'AttachmentList';
  textResourceBindings?: { title?: ExprValToActualOrExpr<ExprVal.String> };
  dataTypeIds?: string[];
  links?: boolean;
  groupByDataTypeGrouping?: boolean;
  showDataTypeDescriptions?: boolean;
  dataModelBindings?: undefined;
} & ComponentBase;

// Source hash: 219724988d2b14667ad31a603d11f378c77148a13a6a5a410bc4a3e1f37a21cf
