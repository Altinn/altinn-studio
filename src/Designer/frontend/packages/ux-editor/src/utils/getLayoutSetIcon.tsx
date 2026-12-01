import type { ReactElement } from 'react';
import {
  CardIcon,
  ClipboardIcon,
  DataTaskIcon,
  PdfTaskIcon,
  QuestionmarkIcon,
  ReceiptIcon,
  SignTaskIcon,
  UserControlledSigningIcon,
} from '@designer/icons';
import type { UiFolderLayoutSetModel } from 'app-shared/types/api/dto/UiFolderLayoutSetModel';
import type { BpmnTaskType } from 'app-shared/types/BpmnTaskType';
import type { StudioIconCardIconColors } from '@designer/components';

type BpmnTaskTypeIcon = BpmnTaskType & { userControlledSigning: string };

type IconMetaData = {
  icon: ReactElement;
  iconColor: StudioIconCardIconColors;
};

export const getLayoutSetIcon = (layoutSetModel: UiFolderLayoutSetModel): IconMetaData => {
  const { id, type, taskType } = layoutSetModel;
  return (
    iconByLayoutSetModelType[type] ||
    iconByTaskIdMap[id] ||
    iconByTaskTypeMap[taskType] ||
    defaultIcon
  );
};

const iconByTaskTypeMap: Partial<Record<BpmnTaskTypeIcon, IconMetaData>> = {
  data: { icon: <DataTaskIcon />, iconColor: 'blue' },
  signing: { icon: <SignTaskIcon />, iconColor: 'red' },
  payment: { icon: <CardIcon />, iconColor: 'yellow' },
  // Green like the receipt: both are documents made from the answers, not pages the user fills in.
  pdf: { icon: <PdfTaskIcon />, iconColor: 'green' },
  userControlledSigning: { icon: <UserControlledSigningIcon />, iconColor: 'green' },
};

const iconByTaskIdMap: Record<string, IconMetaData> = {
  CustomReceipt: { icon: <ReceiptIcon />, iconColor: 'green' },
};

const iconByLayoutSetModelType: Record<string, IconMetaData> = {
  subform: { icon: <ClipboardIcon />, iconColor: 'blue' },
};

const defaultIcon: IconMetaData = {
  icon: <QuestionmarkIcon />,
  iconColor: 'grey',
};
