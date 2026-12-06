import React from 'react';
import classes from './ConfigContent.module.css';
import { useTranslation } from 'react-i18next';
import { useBpmnContext } from '../../../contexts/BpmnContext';
import { EditTaskId } from './EditTaskId/EditTaskId';
import {
  StudioDetails,
  StudioDisplayTile,
  useStudioRecommendedNextActionContext,
} from '@designer/components';
import { EditDataTypes } from './EditDataTypes';
import { useBpmnApiContext } from '../../../contexts/BpmnApiContext';
import { EditActions } from './EditActions';
import { EditPolicy } from './EditPolicy';
import { PaymentPolicyWarning } from './PaymentPolicyWarning';
import { EditDataTypesToSign } from './EditDataTypesToSign';
import { EditUniqueFromSignaturesInDataTypes } from './EditUniqueFromSignaturesInDataTypes';
import { StudioModeler } from '../../../utils/bpmnModeler/StudioModeler';
import { RecommendedActionChangeName } from './EditLayoutSetNameRecommendedAction/RecommendedActionChangeName';
import { ConfigContentContainer } from './ConfigContentContainer';
import { getTaskIdForLayoutSet } from 'app-shared/utils/layoutSetsUtils';
import { EditLayoutSetName } from './EditLayoutSetName';
import { EditUserControlledImplementation } from './EditUserControlledImplementation';
import { EditCorrespondenceResource } from './EditCorrespondenceResource';
import { TaskUtils } from '../../../utils/taskUtils';
import { MainSettingsHeader } from 'app-shared/components/MainSettingsHeader/MainSettingsHeader';

export const ConfigContent = (): React.ReactElement => {
  const { t } = useTranslation();
  const { bpmnDetails } = useBpmnContext();
  const { layoutSets, availableDataModelIds } = useBpmnApiContext();
  const layoutSet = layoutSets?.find((set) => getTaskIdForLayoutSet(set) === bpmnDetails.id);
  const existingDataTypeForTask = layoutSet?.dataType;
  const isSigningTask = bpmnDetails.taskType === 'signing';
  const isUserControlledSigningTask = TaskUtils.isUserControlledSigning(bpmnDetails.element);
  const shouldDisplayEditDataTypesToSign = isSigningTask || isUserControlledSigningTask;

  const taskHasConnectedLayoutSet = layoutSets?.some(
    (set) => getTaskIdForLayoutSet(set) === bpmnDetails.id,
  );
  const { shouldDisplayAction } = useStudioRecommendedNextActionContext();

  const studioModeler = new StudioModeler();
  const tasks = studioModeler.getAllTasksByType('bpmn:Task');
  const isFirstSigningTask = tasks
    .filter((item) =>
      TaskUtils.isSigningTask(item.businessObject.extensionElements?.values[0]?.taskType),
    )
    .some((item, index) => item.id === bpmnDetails.id && index === 0);

  if (shouldDisplayAction(bpmnDetails.id)) {
    return (
      <ConfigContentContainer className={classes.recommendedActionBackdrop}>
        <div className={classes.recommendedActionContentBackdrop}>
          <RecommendedActionChangeName />
        </div>
      </ConfigContentContainer>
    );
  }

  return (
    <ConfigContentContainer className={classes.sectionHeader}>
      <div className={classes.configContent}>
        <MainSettingsHeader />
        {bpmnDetails.taskType === 'payment' && <PaymentPolicyWarning />}
        <EditTaskId />
        {taskHasConnectedLayoutSet && (
          <EditDataTypes
            connectedTaskId={getTaskIdForLayoutSet(layoutSet)}
            dataModelIds={availableDataModelIds}
            existingDataTypeForTask={existingDataTypeForTask}
          />
        )}
        <StudioDisplayTile
          label={t('process_editor.configuration_panel_name_label')}
          value={bpmnDetails.name}
          className={classes.displayTile}
          showPadlock={false}
        />
        {shouldDisplayEditDataTypesToSign && (
          <>
            <EditDataTypesToSign key={`${bpmnDetails.id}-dataTypes`} />
            {!isFirstSigningTask && (
              <EditUniqueFromSignaturesInDataTypes key={`${bpmnDetails.id}-uniqueSignature`} />
            )}
          </>
        )}
        {isUserControlledSigningTask && (
          <>
            <EditUserControlledImplementation key={`${bpmnDetails.id}-interfaceImplementation`} />
            <EditCorrespondenceResource key={`${bpmnDetails.id}-correspondenceResource`} />
          </>
        )}
        <div>
          {taskHasConnectedLayoutSet && (
            <StudioDetails>
              <StudioDetails.Summary>
                {t('process_editor.configuration_panel_design_title')}
              </StudioDetails.Summary>
              <StudioDetails.Content className={classes.detailsContent}>
                <EditLayoutSetName existingLayoutSetName={layoutSet.id} />
                <EditDataTypes
                  connectedTaskId={getTaskIdForLayoutSet(layoutSet)}
                  dataModelIds={availableDataModelIds}
                  existingDataTypeForTask={existingDataTypeForTask}
                />
              </StudioDetails.Content>
            </StudioDetails>
          )}
          <StudioDetails>
            <StudioDetails.Summary>
              {t('process_editor.configuration_panel_actions_title')}
            </StudioDetails.Summary>
            <StudioDetails.Content className={classes.detailsContent}>
              <EditActions />
            </StudioDetails.Content>
          </StudioDetails>
          <StudioDetails>
            <StudioDetails.Summary>
              {t('process_editor.configuration_panel_policy_title')}
            </StudioDetails.Summary>
            <StudioDetails.Content className={classes.detailsContent}>
              <EditPolicy />
            </StudioDetails.Content>
          </StudioDetails>
        </div>
      </div>
    </ConfigContentContainer>
  );
};
