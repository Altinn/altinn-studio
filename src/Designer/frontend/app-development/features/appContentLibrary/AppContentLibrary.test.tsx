import { describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import AppContentLibrary from './AppContentLibrary';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { renderWithProviders } from '../../test/mocks';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { onlineManager } from '@tanstack/react-query';
import type { QueryClient } from '@tanstack/react-query';
import type {
  CodeListDataWithTextResources,
  CodeListIdSource,
  CodeListWithMetadata,
  ContentLibraryConfig,
  PagesConfig,
  TextResourceWithLanguage,
} from '@designer/content-library';
import { CodeListUsageTaskType, PageName } from '@designer/content-library';
import type { OptionListReferences } from 'app-shared/types/OptionListReferences';
import { optionList1Data, optionListDataList } from './test-data/optionListDataList';
import { label1ResourceNb, textResources } from './test-data/textResources';
import type { ITextResourcesObjectFormat } from 'app-shared/types/global';
import { codeListTitles } from './test-data/codeListTitles';
import { RoutePaths } from '../../enums/RoutePaths';

// Mocks:
vi.mock('@designer/content-library', async () => ({
  ...(await vi.importActual('@designer/content-library')),
  ContentLibrary: (props) => MockContentLibrary(props),
}));

const MockContentLibrary = vi
  .fn()
  .mockImplementation(() => <div data-testid={resourceLibraryTestId} />);
const resourceLibraryTestId = 'resource-library';

// Test data:
const org = 'test-org';
const app = 'test-app';
const codeListUsageSource: CodeListIdSource = {
  taskId: 'Task_1',
  taskType: CodeListUsageTaskType.Data,
  layoutName: 'Side1',
  componentIds: ['componentId'],
};

describe('AppContentLibrary', () => {
  it('Renders the content library', async () => {
    renderAppContentLibraryWithData();
    expect(screen.getByTestId(resourceLibraryTestId)).toBeInTheDocument();
  });

  it('Renders the library with the landing page by default', async () => {
    renderAppContentLibraryWithData();
    expect(retrieveConfig().router.location).toBe(PageName.LandingPage);
  });

  it('Renders the library with the element type page given by the URL', async () => {
    renderAppContentLibraryWithData({ libraryPath: PageName.CodeLists });
    expect(retrieveConfig().router.location).toBe(PageName.CodeLists);
  });

  it('renders a spinner when waiting for option lists', () => {
    renderAppContentLibrary();
    const spinner = screen.getByLabelText(textMock('general.loading'));
    expect(spinner).toBeInTheDocument();
  });

  it('Renders an error message when the option lists query fails', async () => {
    const getOptionLists = () => Promise.reject(new Error('Test error'));
    renderAppContentLibrary({ queries: { getOptionLists } });
    await waitFor(() =>
      expect(screen.queryByLabelText(textMock('general.loading'))).not.toBeInTheDocument(),
    );
    const errorMessage = screen.getByText(textMock('app_content_library.fetch_error'));
    expect(errorMessage).toBeInTheDocument();
  });

  it('Renders an error message when getAvailableResourcesFromOrg fails', async () => {
    const getAvailableResourcesFromOrg = () => Promise.reject(new Error('Test error'));
    renderAppContentLibrary({ queries: { getAvailableResourcesFromOrg } });
    await waitFor(() =>
      expect(screen.queryByLabelText(textMock('general.loading'))).not.toBeInTheDocument(),
    );
    const errorMessage = screen.getByText(textMock('app_content_library.fetch_error'));
    expect(errorMessage).toBeInTheDocument();
  });

  it('Passes the code list usages to the library when the usage lookup succeeds', () => {
    const optionListUsages: OptionListReferences = [
      { optionListId: optionList1Data.title, optionListIdSources: [codeListUsageSource] },
    ];
    const queryClient = createQueryClientWithData();
    queryClient.setQueryData([QueryKey.OptionListsUsage, org, app], optionListUsages);
    renderAppContentLibrary({ queryClient });

    const { codeListsUsages, codeListsUsagesUnknown, codeListsUsagesLoading } =
      retrievePagesConfig().codeListsWithTextResources;
    expect(codeListsUsages).toEqual([
      { codeListId: optionList1Data.title, codeListIdSources: [codeListUsageSource] },
    ]);
    expect(codeListsUsagesUnknown).toBe(false);
    expect(codeListsUsagesLoading).toBe(false);
  });

  it('Tells the library that the code list usages are loading while the usage lookup runs again', async () => {
    const getOptionListsReferences = () => new Promise<OptionListReferences>(() => {});
    const queryClient = createQueryClientWithData();
    await queryClient.invalidateQueries({ queryKey: [QueryKey.OptionListsUsage, org, app] });
    renderAppContentLibrary({ queries: { getOptionListsReferences }, queryClient });

    await waitFor(() =>
      expect(retrieveLatestPagesConfig().codeListsWithTextResources.codeListsUsagesLoading).toBe(
        true,
      ),
    );
    const { codeListsUsages, codeListsUsagesUnknown } =
      retrieveLatestPagesConfig().codeListsWithTextResources;
    expect(codeListsUsages).toEqual([]);
    expect(codeListsUsagesUnknown).toBe(false);
  });

  it('Tells the library that the code list usages are loading while the usage lookup waits to go online', async () => {
    onlineManager.setOnline(false);
    try {
      const queryClient = createQueryClientWithData();
      await queryClient.invalidateQueries({ queryKey: [QueryKey.OptionListsUsage, org, app] });
      renderAppContentLibrary({ queryClient });

      await waitFor(() =>
        expect(queryClient.getQueryState([QueryKey.OptionListsUsage, org, app])?.fetchStatus).toBe(
          'paused',
        ),
      );
      expect(retrieveLatestPagesConfig().codeListsWithTextResources.codeListsUsagesLoading).toBe(
        true,
      );
    } finally {
      onlineManager.setOnline(true);
    }
  });

  it('Renders the library with unknown code list usages when the usage lookup fails', async () => {
    const getOptionListsReferences = () => Promise.reject(new Error('Test error'));
    const queryClient = createQueryClientWithData();
    queryClient.removeQueries({ queryKey: [QueryKey.OptionListsUsage, org, app] });
    renderAppContentLibrary({ queries: { getOptionListsReferences }, queryClient });

    await screen.findByTestId(resourceLibraryTestId);
    const { codeListsUsages, codeListsUsagesUnknown } =
      retrievePagesConfig().codeListsWithTextResources;
    expect(codeListsUsages).toBeUndefined();
    expect(codeListsUsagesUnknown).toBe(true);
  });

  it('Renders the library with unknown code list usages when the usage lookup returns nothing', () => {
    const queryClient = createQueryClientWithData();
    queryClient.setQueryData([QueryKey.OptionListsUsage, org, app], null);
    renderAppContentLibrary({ queryClient });

    const { codeListsUsages, codeListsUsagesUnknown } =
      retrievePagesConfig().codeListsWithTextResources;
    expect(codeListsUsages).toBeUndefined();
    expect(codeListsUsagesUnknown).toBe(true);
  });

  it('Renders with the given code lists', () => {
    renderAppContentLibraryWithData();
    const codeListDataList = retrievePagesConfig().codeListsWithTextResources.codeListDataList;
    const expectedData: CodeListDataWithTextResources[] = optionListDataList;
    expect(codeListDataList).toEqual(expectedData);
  });

  it('Renders with the given text resources', () => {
    renderAppContentLibraryWithData();
    const textResourcesData = retrievePagesConfig().codeListsWithTextResources.textResources;
    expect(textResourcesData).toEqual(textResources);
  });

  it('Renders with the given code list titles', () => {
    renderAppContentLibraryWithData();
    const codeListTitlesData = retrievePagesConfig().codeListsWithTextResources.externalResources;
    expect(codeListTitlesData).toEqual(codeListTitles);
  });

  it('calls uploadOptionList with correct data when onUploadCodeList is triggered', async () => {
    const uploadOptionList = vi.fn();
    const file = new File([''], 'list.json');
    renderAppContentLibraryWithData({ queries: { uploadOptionList } });

    retrievePagesConfig().codeListsWithTextResources.onUploadCodeList(file);
    await waitFor(() => expect(uploadOptionList).toHaveBeenCalled());

    expect(uploadOptionList).toHaveBeenCalledTimes(1);
    expect(uploadOptionList).toHaveBeenCalledWith(org, app, expect.any(FormData));
    const formData: FormData = uploadOptionList.mock.calls[0][2];
    expect(formData.get('file')).toBe(file);
  });

  it('renders success toast when onUploadOptionList is called successfully', async () => {
    renderAppContentLibraryWithData();
    const file = new File([''], 'list.json');

    retrievePagesConfig().codeListsWithTextResources.onUploadCodeList(file);
    await waitFor(() => expect(queriesMock.uploadOptionList).toHaveBeenCalled());

    const successMessage = textMock('ux_editor.modal_properties_code_list_upload_success');
    expect(screen.getByText(successMessage)).toBeInTheDocument();
  });

  it('renders error toast when onUploadOptionList is rejected with unknown error code', async () => {
    const uploadOptionList = vi.fn().mockImplementation(() => Promise.reject({ response: {} }));
    const file = new File([''], 'list.json');
    renderAppContentLibraryWithData({ queries: { uploadOptionList } });

    retrievePagesConfig().codeListsWithTextResources.onUploadCodeList(file);
    await waitFor(() => expect(uploadOptionList).toHaveBeenCalled());

    const errorMessage = textMock('ux_editor.modal_properties_code_list_upload_generic_error');
    expect(screen.getByText(errorMessage)).toBeInTheDocument();
  });

  it('calls updateOptionList with correct data when onUpdateCodeList is triggered', async () => {
    const { title, data: codeList } = optionList1Data;
    const codeListWithMetadata: CodeListWithMetadata = { title, codeList };
    renderAppContentLibraryWithData();

    retrievePagesConfig().codeListsWithTextResources.onUpdateCodeList(codeListWithMetadata);
    await waitFor(() => expect(queriesMock.updateOptionList).toHaveBeenCalled());

    expect(queriesMock.updateOptionList).toHaveBeenCalledTimes(1);
    expect(queriesMock.updateOptionList).toHaveBeenCalledWith(org, app, title, codeList);
  });

  it('calls updateOptionListId with correct data when onUpdateCodeListId is triggered', async () => {
    const { title: currentName } = optionList1Data;
    const newName = 'newName';
    renderAppContentLibraryWithData();

    retrievePagesConfig().codeListsWithTextResources.onUpdateCodeListId(currentName, newName);
    await waitFor(() => expect(queriesMock.updateOptionListId).toHaveBeenCalled());

    expect(queriesMock.updateOptionListId).toHaveBeenCalledTimes(1);
    expect(queriesMock.updateOptionListId).toHaveBeenCalledWith(org, app, currentName, newName);
  });

  it('calls onUpdateOptionList with correct data when onCreateCodeList is triggered', async () => {
    const { title, data: codeList } = optionList1Data;
    const newCodeList: CodeListWithMetadata = { title, codeList };
    renderAppContentLibraryWithData();

    retrievePagesConfig().codeListsWithTextResources.onCreateCodeList(newCodeList);
    await waitFor(() => expect(queriesMock.updateOptionList).toHaveBeenCalled());

    expect(queriesMock.updateOptionList).toHaveBeenCalledTimes(1);
    expect(queriesMock.updateOptionList).toHaveBeenCalledWith(org, app, title, codeList);
  });

  it('calls deleteOptionList with correct data when onDeleteCodeList is triggered', async () => {
    renderAppContentLibraryWithData();

    retrievePagesConfig().codeListsWithTextResources.onDeleteCodeList(optionList1Data.title);
    await waitFor(() => expect(queriesMock.deleteOptionList).toHaveBeenCalled());

    expect(queriesMock.deleteOptionList).toHaveBeenCalledTimes(1);
    expect(queriesMock.deleteOptionList).toHaveBeenCalledWith(org, app, optionList1Data.title);
  });

  it('Calls upsertTextResource with correct data when onUpdateTextResource is triggered', async () => {
    const language = 'nb';
    const textResource = label1ResourceNb;
    const textResourceWithLanguage: TextResourceWithLanguage = { language, textResource };
    renderAppContentLibraryWithData();

    retrievePagesConfig().codeListsWithTextResources.onUpdateTextResource(textResourceWithLanguage);
    await waitFor(() => expect(queriesMock.upsertTextResources).toHaveBeenCalled());

    expect(queriesMock.upsertTextResources).toHaveBeenCalledTimes(1);
    const expectedPayload: ITextResourcesObjectFormat = {
      [textResource.id]: textResource.value,
    };
    expect(queriesMock.upsertTextResources).toHaveBeenCalledWith(
      org,
      app,
      language,
      expectedPayload,
    );
  });

  it('calls importCodeListFromOrg with correct data when onImportCodeListFromOrg is triggered', async () => {
    const codeListId = 'codeListId';
    renderAppContentLibraryWithData();

    retrievePagesConfig().codeListsWithTextResources.onImportCodeListFromOrg(codeListId);
    await waitFor(() => expect(queriesMock.importCodeListFromOrgToApp).toHaveBeenCalled());

    expect(queriesMock.importCodeListFromOrgToApp).toHaveBeenCalledTimes(1);
    expect(queriesMock.importCodeListFromOrgToApp).toHaveBeenCalledWith(org, app, codeListId);
  });

  it('Renders with the app library heading', () => {
    renderAppContentLibraryWithData();
    expect(retrieveConfig().heading).toBe(textMock('app_content_library.library_heading'));
  });
});

type RenderAppContentLibraryProps = {
  queries?: Partial<ServicesContextProps>;
  queryClient?: QueryClient;
  libraryPath?: string;
};

const renderAppContentLibrary = ({
  queries = {},
  queryClient = createQueryClientMock(),
  libraryPath = '',
}: RenderAppContentLibraryProps = {}): void => {
  const path = `/${org}/${app}/${RoutePaths.ContentLibrary}/${libraryPath}`;
  const pathTemplate = `/:org/:app/${RoutePaths.ContentLibrary}/:elementType?`;
  renderWithProviders(queries, queryClient, {}, path, pathTemplate)(<AppContentLibrary />);
};

function renderAppContentLibraryWithData(
  props?: Omit<RenderAppContentLibraryProps, 'queryClient'>,
): void {
  const queryClient = createQueryClientWithData();
  renderAppContentLibrary({ ...props, queryClient });
}

function createQueryClientWithData(): QueryClient {
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.OptionLists, org, app], optionListDataList);
  queryClient.setQueryData([QueryKey.OptionListsUsage, org, app], []);
  queryClient.setQueryData([QueryKey.TextResources, org, app], textResources);
  queryClient.setQueryData([QueryKey.AvailableOrgResources, org], codeListTitles);
  return queryClient;
}

function retrievePagesConfig(): PagesConfig {
  return retrieveConfig().pages;
}

function retrieveConfig(): ContentLibraryConfig {
  return MockContentLibrary.mock.calls[0][0];
}

function retrieveLatestPagesConfig(): PagesConfig {
  return MockContentLibrary.mock.lastCall[0].pages;
}
