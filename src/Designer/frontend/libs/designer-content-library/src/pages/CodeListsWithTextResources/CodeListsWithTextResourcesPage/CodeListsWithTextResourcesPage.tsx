import React, { useCallback, useMemo, useState } from 'react';
import type { TextResource } from '@designer/pure-functions';
import { StudioAlert, StudioHeading } from '@designer/components';
import { useTranslation } from 'react-i18next';
import { CodeListsActionsBar } from './CodeListsActionsBar';
import { CodeListsWithTextResources } from './CodeListsWithTextResources';
import { CodeListsCounterMessage } from './CodeListsCounterMessage';
import classes from './CodeListsWithTextResourcesPage.module.css';
import { ArrayUtils, FileNameUtils } from '@designer/pure-functions';
import type { CodeListReference } from './types/CodeListReference';
import {
  createTextResourceWithLanguage,
  filterCodeLists,
  getTextResourcesForLanguage,
} from './utils';
import type { TextResourceWithLanguage } from '../../../types/TextResourceWithLanguage';
import type { TextResources } from '../../../types/TextResources';
import type { CodeListWithMetadata } from './types/CodeListWithMetadata';
import type { ExternalResource } from 'app-shared/types/ExternalResource';
import { InfoBox } from '../../../components/InfoBox';
import { PageName } from '../../../types/PageName';
import type { CodeListDataWithTextResources } from '../../../types/CodeListDataWithTextResources';

export type CodeListsWithTextResourcesPageProps = {
  codeListDataList: CodeListDataWithTextResources[];
  onCreateCodeList: (newCodeList: CodeListWithMetadata) => void;
  onCreateTextResource: (textResource: TextResourceWithLanguage) => void;
  onDeleteCodeList: (codeListId: string) => void;
  onUpdateCodeListId: (codeListId: string, newCodeListId: string) => void;
  onUpdateCodeList: (updatedCodeList: CodeListWithMetadata) => void;
  onUpdateTextResource: (textResource: TextResourceWithLanguage) => void;
  onUploadCodeList: (uploadedCodeList: File) => void;
  codeListsUsages?: CodeListReference[];
  /** Whether it is unknown which code lists the components use. Deleting and renaming code lists is then locked. */
  codeListsUsagesUnknown?: boolean;
  /** Whether the uses of the code lists are being looked up again. Deleting and renaming code lists is then locked. */
  codeListsUsagesLoading?: boolean;
  textResources?: TextResources;
  externalResources?: ExternalResource[];
  onImportCodeListFromOrg?: (codeListId: string) => void;
};

export function CodeListsWithTextResourcesPage({
  codeListDataList,
  onCreateCodeList,
  onCreateTextResource,
  onDeleteCodeList,
  onUpdateCodeListId,
  onUpdateCodeList,
  onUpdateTextResource,
  onUploadCodeList,
  codeListsUsages,
  codeListsUsagesUnknown,
  codeListsUsagesLoading,
  textResources,
  externalResources,
  onImportCodeListFromOrg,
}: CodeListsWithTextResourcesPageProps): React.ReactElement {
  const { t } = useTranslation();
  const [searchString, setSearchString] = useState<string>('');
  const [codeListInEditMode, setCodeListInEditMode] = useState<string | undefined>(undefined);

  const codeListIsEmpty: boolean = codeListDataList.length === 0;

  const filteredCodeLists: CodeListDataWithTextResources[] = useMemo(
    () => filterCodeLists(codeListDataList, searchString),
    [codeListDataList, searchString],
  );

  const textResourcesForLanguage = useMemo(
    () => getTextResourcesForLanguage(language, textResources),
    [textResources],
  );

  const handleCreateTextResource = useCallback(
    (textResource: TextResource) => {
      const updatedTextResource = createTextResourceWithLanguage(language, textResource);
      onCreateTextResource(updatedTextResource);
    },
    [onCreateTextResource],
  );

  const handleUpdateTextResource = useCallback(
    (textResource: TextResource) => {
      const updatedTextResource = createTextResourceWithLanguage(language, textResource);
      onUpdateTextResource(updatedTextResource);
    },
    [onUpdateTextResource],
  );

  const codeListTitles = ArrayUtils.mapByKey<CodeListDataWithTextResources, 'title'>(
    codeListDataList,
    'title',
  );

  const handleUploadCodeList = (uploadedCodeList: File): void => {
    setCodeListInEditMode(FileNameUtils.removeExtension(uploadedCodeList.name));
    onUploadCodeList(uploadedCodeList);
  };

  const handleUpdateCodeListId = (codeListId: string, newCodeListId: string): void => {
    setCodeListInEditMode(newCodeListId);
    onUpdateCodeListId(codeListId, newCodeListId);
  };

  return (
    <div className={classes.codeListsContainer}>
      <StudioHeading level={1}>
        {t('app_content_library.code_lists_with_text_resources.page_name')}
      </StudioHeading>
      <CodeListsCounterMessage codeListsCount={codeListDataList.length} />
      <CodeListsActionsBar
        onCreateCodeList={onCreateCodeList}
        onCreateTextResource={handleCreateTextResource}
        onUpdateTextResource={handleUpdateTextResource}
        onUploadCodeList={handleUploadCodeList}
        codeListNames={codeListTitles}
        onSetSearchString={setSearchString}
        textResources={textResourcesForLanguage}
        externalResources={externalResources}
        onImportCodeListFromOrg={onImportCodeListFromOrg}
      />
      {codeListsUsagesUnknown && (
        <StudioAlert data-color='warning'>
          {t('app_content_library.code_lists_with_text_resources.code_list_usages_unknown')}
        </StudioAlert>
      )}
      <CodeListsWithTextResources
        codeListDataList={filteredCodeLists}
        onCreateTextResource={handleCreateTextResource}
        onDeleteCodeList={onDeleteCodeList}
        onUpdateCodeListId={handleUpdateCodeListId}
        onUpdateCodeList={onUpdateCodeList}
        onUpdateTextResource={handleUpdateTextResource}
        codeListInEditMode={codeListInEditMode}
        codeListNames={codeListTitles}
        codeListsUsages={codeListsUsages}
        codeListsUsagesUnknown={codeListsUsagesUnknown}
        codeListsUsagesLoading={codeListsUsagesLoading}
        textResources={textResourcesForLanguage}
      />
      {codeListIsEmpty && <InfoBox pageName={PageName.CodeListsWithTextResources} />}
    </div>
  );
}

const language: string = 'nb'; // Todo: Let the user choose the language: https://github.com/Altinn/altinn-studio/issues/14572
