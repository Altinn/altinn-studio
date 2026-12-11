import React, { type JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'react-toastify';
import {
  StudioPageError,
  StudioRecommendedNextActionContextProvider,
  StudioPageSpinner,
} from '@designer/components';
import { Canvas } from './components/Canvas';
import { BpmnContextProvider } from './contexts/BpmnContext';
import { ConfigPanel } from './components/ConfigPanel';

import classes from './ProcessEditor.module.css';
import { BpmnApiContextProvider } from './contexts/BpmnApiContext';
import { BpmnConfigPanelFormContextProvider } from './contexts/BpmnConfigPanelContext';
import type { MetadataForm } from 'app-shared/types/BpmnMetadataForm';
import type { OnProcessTaskEvent } from './types/OnProcessTask';
import { OnProcessTaskAddHandler } from './handlers/OnProcessTaskAddHandler';
import { OnProcessTaskRemoveHandler } from './handlers/OnProcessTaskRemoveHandler';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { useBpmnQuery } from 'app-shared/hooks/queries/useBpmnQuery';
import { useBpmnMutation } from 'app-shared/hooks/mutations/useBpmnMutation';
import { useAppMetadataQuery } from 'app-shared/hooks/queries';
import { useAppMetadataModelIdsQuery } from 'app-shared/hooks/queries/useAppMetadataModelIdsQuery';
import { useLayoutSetsQuery } from 'app-shared/hooks/queries/useLayoutSetsQuery';
import { useCustomReceiptLayoutSetName } from 'app-shared/hooks/useCustomReceiptLayoutSetName';
import { useAppPolicyQuery } from 'app-development/hooks/queries';
import {
  useAddAppPolicyRuleMutation,
  useRemoveAppPolicyRuleMutation,
} from 'app-development/hooks/mutations';
import { useAddLayoutSetMutation } from 'app-development/hooks/mutations/useAddLayoutSetMutation';
import { useDeleteLayoutSetMutation } from 'app-development/hooks/mutations/useDeleteLayoutSetMutation';
import { useUpdateLayoutSetIdMutation } from 'app-development/hooks/mutations/useUpdateLayoutSetIdMutation';
import { useUpdateProcessDataTypesMutation } from 'app-development/hooks/mutations/useUpdateProcessDataTypesMutation';
import { useAddDataTypeToAppMetadata } from 'app-development/hooks/mutations/useAddDataTypeToAppMetadata';
import { useDeleteDataTypeFromAppMetadata } from 'app-development/hooks/mutations/useDeleteDataTypeFromAppMetadata';
import { useRequireActionOnDataTypeMutation } from 'app-development/hooks/mutations/useRequireActionOnDataTypeMutation';

export type ProcessEditorProps = {
  signatureAccessSupported?: boolean;
};

export const ProcessEditor = ({
  signatureAccessSupported = false,
}: ProcessEditorProps): JSX.Element => {
  const { t } = useTranslation();
  const { org, app } = useStudioEnvironmentParams();

  const {
    data: currentPolicy,
    isPending: isPendingCurrentPolicy,
    refetch: refetchPolicy,
  } = useAppPolicyQuery(org, app);
  const { mutateAsync: addApplicationPolicyRule } = useAddAppPolicyRuleMutation(org, app);
  const { mutate: removeApplicationPolicyRule } = useRemoveAppPolicyRuleMutation(org, app);
  // The editor imports the process once, when it opens. Renaming or deleting a subform's UI folder changes the saved
  // process outside the editor, so open on the saved process, not a cached copy that a save would write back.
  const {
    data: bpmnXml,
    isError: hasBpmnQueryError,
    isFetchedAfterMount: hasFetchedSavedBpmn,
    refetch: refetchBpmn,
  } = useBpmnQuery(org, app, true, { refetchOnMount: 'always' });
  const { mutateAsync: mutateBpmn, isPending: mutateBpmnPending } = useBpmnMutation(org, app);
  const { mutate: mutateLayoutSetId, isPending: mutateLayoutSetIdPending } =
    useUpdateLayoutSetIdMutation(org, app);
  const { mutate: addLayoutSet, isPending: addLayoutSetPending } = useAddLayoutSetMutation(
    org,
    app,
  );
  const { mutate: deleteLayoutSet, isPending: deleteLayoutSetPending } = useDeleteLayoutSetMutation(
    org,
    app,
  );
  const { mutate: mutateDataTypes, isPending: updateDataTypePending } =
    useUpdateProcessDataTypesMutation(org, app);
  const { mutateAsync: addDataTypeToAppMetadata } = useAddDataTypeToAppMetadata(org, app);
  const { mutateAsync: requireActionOnDataType } = useRequireActionOnDataTypeMutation(org, app);
  const { mutate: deleteDataTypeFromAppMetadata } = useDeleteDataTypeFromAppMetadata(org, app);

  const {
    data: appMetadata,
    isPending: appMetadataPending,
    refetch: refetchAppMetadata,
  } = useAppMetadataQuery(org, app);
  const { data: availableDataModelIds, isPending: availableDataModelIdsPending } =
    useAppMetadataModelIdsQuery(org, app);
  const { data: allDataModelIds, isPending: allDataModelIdsPending } = useAppMetadataModelIdsQuery(
    org,
    app,
    false,
  );
  const { data: layoutSets } = useLayoutSetsQuery(org, app);
  const existingCustomReceiptLayoutSetId: string | undefined = useCustomReceiptLayoutSetName(
    org,
    app,
  );

  const pendingApiOperations: boolean =
    mutateBpmnPending ||
    mutateLayoutSetIdPending ||
    addLayoutSetPending ||
    deleteLayoutSetPending ||
    updateDataTypePending ||
    appMetadataPending ||
    availableDataModelIdsPending ||
    allDataModelIdsPending ||
    isPendingCurrentPolicy;

  const saveBpmn = async (xml: string, metadata?: MetadataForm): Promise<void> => {
    const formData = new FormData();
    formData.append('content', new Blob([xml]));
    formData.append('metadata', JSON.stringify(metadata));

    await mutateBpmn(
      { form: formData },
      {
        onError: () => {
          toast.error(t('process_editor.save_bpmn_xml_error'));
        },
      },
    );
  };

  const getSavedBpmn = async (): Promise<string> => {
    const { data } = await refetchBpmn({ throwOnError: true });
    return data;
  };

  const getDataTypeTaskIds = async (dataTypeId: string): Promise<string[] | undefined> => {
    const { data } = await refetchAppMetadata({ throwOnError: true });
    const dataType = data?.dataTypes?.find(({ id }) => id === dataTypeId);
    if (!dataType) return undefined;
    return dataType.taskIds ?? (dataType.taskId ? [dataType.taskId] : []);
  };

  const onProcessTaskAdd = (taskMetadata: OnProcessTaskEvent): void => {
    new OnProcessTaskAddHandler(
      org,
      app,
      currentPolicy,
      signatureAccessSupported,
      addLayoutSet,
      addApplicationPolicyRule,
      async () => (await refetchPolicy({ throwOnError: true })).data,
      getDataTypeTaskIds,
      (dataTypeId, action) => requireActionOnDataType({ dataTypeId, action }),
      addDataTypeToAppMetadata,
    ).handleOnProcessTaskAdd(taskMetadata);
  };

  const onProcessTaskRemove = (taskMetadata: OnProcessTaskEvent): void => {
    new OnProcessTaskRemoveHandler(
      org,
      app,
      layoutSets,
      removeApplicationPolicyRule,
      deleteDataTypeFromAppMetadata,
      deleteLayoutSet,
    ).handleOnProcessTaskRemove(taskMetadata);
  };

  if (appMetadataPending || isPendingCurrentPolicy) {
    return <StudioPageSpinner spinnerTitle={t('process_editor.loading')} />;
  }

  if (!hasFetchedSavedBpmn) {
    return <StudioPageSpinner spinnerTitle={t('process_editor.loading')} showSpinnerTitle />;
  }

  if (hasBpmnQueryError || bpmnXml === null) {
    return <NoBpmnFoundAlert />;
  }

  if (bpmnXml === undefined) {
    return <StudioPageSpinner spinnerTitle={t('process_editor.loading')} showSpinnerTitle />;
  }

  return (
    <BpmnContextProvider bpmnXml={bpmnXml}>
      <BpmnApiContextProvider
        availableDataTypeIds={appMetadata?.dataTypes?.map((dataType) => dataType.id)}
        availableDataModelIds={availableDataModelIds}
        allDataModelIds={allDataModelIds}
        layoutSets={layoutSets}
        pendingApiOperations={pendingApiOperations}
        existingCustomReceiptLayoutSetId={existingCustomReceiptLayoutSetId}
        addLayoutSet={addLayoutSet}
        deleteLayoutSet={deleteLayoutSet}
        mutateLayoutSetId={mutateLayoutSetId}
        mutateDataTypes={mutateDataTypes}
        saveBpmn={saveBpmn}
        getSavedBpmn={getSavedBpmn}
        onProcessTaskAdd={onProcessTaskAdd}
        onProcessTaskRemove={onProcessTaskRemove}
      >
        <BpmnConfigPanelFormContextProvider>
          <StudioRecommendedNextActionContextProvider>
            <div className={classes.container}>
              <Canvas />
              <ConfigPanel />
            </div>
          </StudioRecommendedNextActionContextProvider>
        </BpmnConfigPanelFormContextProvider>
      </BpmnApiContextProvider>
    </BpmnContextProvider>
  );
};

const NoBpmnFoundAlert = (): React.ReactElement => {
  const { t } = useTranslation();
  return (
    <StudioPageError
      title={t('process_editor.fetch_bpmn_error_title')}
      message={t('process_editor.fetch_bpmn_error_message')}
    />
  );
};
