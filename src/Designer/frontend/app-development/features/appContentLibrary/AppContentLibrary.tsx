import type {
  CodeListDataWithTextResources,
  CodeListReference,
  CodeListWithMetadata,
  TextResourceWithLanguage,
} from '@designer/content-library';
import { ContentLibrary } from '@designer/content-library';
import type { ReactElement } from 'react';
import React, { useCallback } from 'react';
import {
  useOptionListsQuery,
  useOptionListsReferencesQuery,
  useTextResourcesQuery,
} from 'app-shared/hooks/queries';
import { useStudioEnvironmentParams } from 'app-shared/hooks/useStudioEnvironmentParams';
import { mapToCodeListDataList } from './utils/mapToCodeListDataList';
import { StudioPageError, StudioPageSpinner } from '@designer/components';
import { useTranslation } from 'react-i18next';
import type { ApiError } from 'app-shared/types/api/ApiError';
import { toast } from 'react-toastify';
import type { HttpError } from 'app-shared/utils/networking';
import { isErrorUnknown } from 'app-shared/utils/ApiErrorUtils';
import {
  useAddOptionListMutation,
  useDeleteOptionListMutation,
  useUpdateOptionListIdMutation,
  useUpdateOptionListMutation,
  useUpsertTextResourceMutation,
} from 'app-shared/hooks/mutations';
import { mapToCodeListUsages } from './utils/mapToCodeListUsages';
import type { OptionListData } from 'app-shared/types/OptionList';
import { mergeQueryStatuses } from 'app-shared/utils/tanstackQueryUtils';
import type { ITextResources } from 'app-shared/types/global';
import { convertTextResourceToMutationArgs } from './utils/convertTextResourceToMutationArgs';
import { useGetAvailableOrgResourcesQuery } from '../../hooks/queries/useGetAvailableOrgResourcesQuery';
import { useImportCodeListFromOrgToAppMutation } from 'app-development/hooks/mutations/useImportCodeListFromOrgToAppMutation';
import type { ExternalResource } from 'app-shared/types/ExternalResource';
import { RoutePaths } from '../../enums/RoutePaths';
import { useContentLibraryRouter } from 'app-shared/hooks/useContentLibraryRouter';

export default function AppContentLibrary(): React.ReactElement {
  const { org, app } = useStudioEnvironmentParams();
  const { t } = useTranslation();
  const { data: optionListDataList, status: optionListDataListStatus } = useOptionListsQuery(
    org,
    app,
  );
  const {
    data: optionListUsages,
    status: optionListUsagesStatus,
    fetchStatus: optionListUsagesFetchStatus,
  } = useOptionListsReferencesQuery(org, app);
  const { data: textResources, status: textResourcesStatus } = useTextResourcesQuery(org, app);
  const { data: availableOrgResources, status: availableOrgResourcesStatus } =
    useGetAvailableOrgResourcesQuery(org);

  // A failed usage lookup does not stop the library from loading. It locks deleting and renaming code lists instead.
  const status = mergeQueryStatuses(
    optionListDataListStatus,
    optionListUsagesStatus === 'pending' ? 'pending' : 'success',
    textResourcesStatus,
    availableOrgResourcesStatus,
  );
  const codeListsUsages: CodeListReference[] | undefined =
    optionListUsagesStatus === 'success' ? mapToCodeListUsages(optionListUsages) : undefined;

  switch (status) {
    case 'pending':
      return <StudioPageSpinner spinnerTitle={t('general.loading')} />;
    case 'error':
      return <StudioPageError message={t('app_content_library.fetch_error')} />;
    case 'success':
      return (
        <AppContentLibraryWithData
          optionListDataList={optionListDataList}
          codeListsUsages={codeListsUsages}
          codeListsUsagesLoading={optionListUsagesFetchStatus !== 'idle'}
          textResources={textResources}
          availableOrgResources={availableOrgResources}
        />
      );
  }
}

type AppContentLibraryWithDataProps = {
  optionListDataList: OptionListData[];
  codeListsUsages: CodeListReference[] | undefined;
  /**
   * A lookup that runs again, or waits to run while offline, keeps its earlier answer until it is done, and that
   * answer may miss a use added since.
   */
  codeListsUsagesLoading: boolean;
  textResources: ITextResources;
  availableOrgResources?: ExternalResource[];
};

function AppContentLibraryWithData({
  optionListDataList,
  codeListsUsages,
  codeListsUsagesLoading,
  textResources,
  availableOrgResources = [],
}: AppContentLibraryWithDataProps): ReactElement {
  const { org, app } = useStudioEnvironmentParams();
  const { mutate: updateOptionList } = useUpdateOptionListMutation(org, app);
  const { mutate: updateOptionListId } = useUpdateOptionListIdMutation(org, app);
  const { mutate: deleteOptionList } = useDeleteOptionListMutation(org, app);
  const { mutate: updateTextResource } = useUpsertTextResourceMutation(org, app);
  const { mutate: importCodeListFromOrg } = useImportCodeListFromOrgToAppMutation(org, app);
  const { t } = useTranslation();
  const router = useContentLibraryRouter(`/${org}/${app}/${RoutePaths.ContentLibrary}`);

  const handleUpload = useUploadOptionList(org, app);

  const codeListDataList: CodeListDataWithTextResources[] =
    mapToCodeListDataList(optionListDataList);

  const handleUpdateCodeListId = (optionListId: string, newOptionListId: string): void => {
    updateOptionListId({ optionListId, newOptionListId });
  };

  const handleUpdate = ({ title, codeList }: CodeListWithMetadata): void => {
    updateOptionList({ optionListId: title, optionList: codeList });
  };

  const handleCreate = ({ title, codeList }: CodeListWithMetadata): void => {
    // OptionsController uses PUT for both creating and updating code lists
    updateOptionList({ optionListId: title, optionList: codeList });
  };

  const handleImportCodeListFromOrg = (codeListId: string): void => {
    importCodeListFromOrg(codeListId);
  };

  const handleUpdateTextResource = useCallback(
    (textResourceWithLanguage: TextResourceWithLanguage): void => {
      const mutationArgs = convertTextResourceToMutationArgs(textResourceWithLanguage);
      updateTextResource(mutationArgs);
    },
    [updateTextResource],
  );

  return (
    <div>
      <ContentLibrary
        heading={t('app_content_library.library_heading')}
        router={router}
        pages={{
          codeListsWithTextResources: {
            codeListDataList,
            onCreateCodeList: handleCreate,
            onDeleteCodeList: deleteOptionList,
            onUpdateCodeListId: handleUpdateCodeListId,
            onUpdateCodeList: handleUpdate,
            onCreateTextResource: handleUpdateTextResource,
            onUpdateTextResource: handleUpdateTextResource,
            onUploadCodeList: handleUpload,
            codeListsUsages,
            codeListsUsagesUnknown: !codeListsUsages,
            codeListsUsagesLoading,
            textResources,
            externalResources: availableOrgResources,
            onImportCodeListFromOrg: handleImportCodeListFromOrg,
          },
          images: {
            images: [],
            onUpdateImage: () => {},
          },
        }}
      />
    </div>
  );
}

function useUploadOptionList(org: string, app: string): (file: File) => void {
  const { mutate: uploadOptionList } = useAddOptionListMutation(org, app, {
    hideDefaultError: (error: HttpError<ApiError>) => isErrorUnknown(error),
  });
  const { t } = useTranslation();

  return useCallback(
    (file: File) =>
      uploadOptionList(file, {
        onSuccess: () => {
          toast.success(t('ux_editor.modal_properties_code_list_upload_success'));
        },
        onError: (error: HttpError<ApiError>) => {
          if (isErrorUnknown(error)) {
            toast.error(t('ux_editor.modal_properties_code_list_upload_generic_error'));
          }
        },
      }),
    [uploadOptionList, t],
  );
}
