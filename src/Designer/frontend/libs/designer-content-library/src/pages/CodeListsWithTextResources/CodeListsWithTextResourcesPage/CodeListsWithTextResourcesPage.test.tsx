import { describe, expect, it, vi } from 'vitest';
import type { RenderResult } from '@testing-library/react';
import { render } from '@testing-library/react';
import type { CodeListsWithTextResourcesPageProps } from './CodeListsWithTextResourcesPage';
import type { CodeListDataWithTextResources } from '../../../types/CodeListDataWithTextResources';
import { CodeListsWithTextResourcesPage } from './CodeListsWithTextResourcesPage';
import userEvent from '@testing-library/user-event';
import type { UserEvent } from '@testing-library/user-event';
import { textMock } from '@designer/testing/mocks/i18nMock';
import {
  codeList1Data,
  codeList2Data,
  codeListDataList,
} from '../../../test-data/codeListDataList';
import { ArrayUtils } from '@designer/pure-functions';
import { label1ResourceNb, textResources } from '../../../test-data/textResources';
import type { TextResource } from '../../../types/TextResource';
import type { TextResourceWithLanguage } from '../../../types/TextResourceWithLanguage';
import { screen, within } from '@designer/ui-test';

const onCreateCodeList = vi.fn();
const onCreateTextResource = vi.fn();
const onDeleteCodeList = vi.fn();
const onUpdateCodeListId = vi.fn();
const onUpdateCodeList = vi.fn();
const onUpdateTextResource = vi.fn();
const onUploadCodeList = vi.fn();
const defaultCodeListPageProps: CodeListsWithTextResourcesPageProps = {
  codeListDataList,
  onDeleteCodeList,
  onUpdateCodeListId,
  onUpdateCodeList,
  onCreateCodeList,
  onCreateTextResource,
  onUpdateTextResource,
  onUploadCodeList,
  codeListsUsages: [],
  textResources,
};

describe('CodeListsWithTextResourcesPage', () => {
  it('renders the codeList page heading', () => {
    renderCodeListsWithTextResourcesPage();
    const codeListHeading = screen.getByRole('heading', {
      name: textMock('app_content_library.code_lists_with_text_resources.page_name'),
    });
    expect(codeListHeading).toBeInTheDocument();
  });

  it('renders a code list counter message', () => {
    renderCodeListsWithTextResourcesPage();
    const codeListCounterMessage = screen.getByText(
      textMock('app_content_library.code_lists_with_text_resources.code_lists_count_info_plural'),
    );
    expect(codeListCounterMessage).toBeInTheDocument();
  });

  it('renders code list actions', async () => {
    const user = userEvent.setup();
    renderCodeListsWithTextResourcesPage();
    const codeListSearchField = screen.getByRole('searchbox');
    await openAddCodeListMenu(user);
    const codeListCreatButton = screen.getByRole('button', {
      name: textMock('app_content_library.code_lists_with_text_resources.create_new_code_list'),
    });
    const codeListUploadButton = screen.getByRole('button', {
      name: textMock('app_content_library.code_lists_with_text_resources.upload_code_list'),
    });
    expect(codeListSearchField).toBeInTheDocument();
    expect(codeListCreatButton).toBeInTheDocument();
    expect(codeListUploadButton).toBeInTheDocument();
  });

  it('renders the code list as a clickable element', () => {
    renderCodeListsWithTextResourcesPage();
    const codeListHeading = getCodeListHeading(codeList1Data.title);
    expect(codeListHeading).toBeInTheDocument();
  });

  it('renders the code list details element', () => {
    renderCodeListsWithTextResourcesPage();
    const codeListDetails = getCodeListDetails(codeList1Data.title);
    expect(codeListDetails).toBeInTheDocument();
  });

  it('renders all code lists when search param matches all lists', async () => {
    const user = userEvent.setup();
    const codeListsSearchParam = 'code';
    renderCodeListsWithTextResourcesPage();
    const searchInput = screen.getByRole('searchbox');
    await user.type(searchInput, codeListsSearchParam);
    ArrayUtils.mapByKey(codeListDataList, 'title').forEach((codeListTitle) => {
      expect(getCodeListHeading(codeListTitle)).toBeInTheDocument();
    });
  });

  it('renders the matching code lists when search param limits result', async () => {
    const user = userEvent.setup();
    const codeListsSearchParam = '2';
    renderCodeListsWithTextResourcesPage();
    const searchInput = screen.getByRole('searchbox');
    await user.type(searchInput, codeListsSearchParam);
    expect(getCodeListHeading(codeList2Data.title)).toBeInTheDocument();
    expect(queryCodeListHeading(codeList1Data.title)).not.toBeInTheDocument();
  });

  it('opens the new code list details when the user has uploaded a code list', async () => {
    const user = userEvent.setup();
    const { rerender } = renderCodeListsWithTextResourcesPage();
    const newCodeListData: CodeListDataWithTextResources = {
      title: 'newCodeList',
      data: [{ value: 'value', label: 'label' }],
    };
    const newCodeListDataList: CodeListDataWithTextResources[] = [
      ...defaultCodeListPageProps.codeListDataList,
      newCodeListData,
    ];

    await uploadCodeList(user, newCodeListData.title);
    rerender(
      <CodeListsWithTextResourcesPage
        {...defaultCodeListPageProps}
        codeListDataList={newCodeListDataList}
      />,
    );

    const openItem = getCodeListDetails(newCodeListData.title);
    expect(openItem).toHaveAttribute('open');
  });

  it('calls onUpdateCodeListId when Id is changed', async () => {
    const user = userEvent.setup();
    renderCodeListsWithTextResourcesPage();
    const additionalChars = 'abc';
    const idToChange = codeList1Data.title;

    const details = getCodeListDetails(idToChange);
    const idButtonLabel = textMock(
      'app_content_library.code_lists_with_text_resources.code_list_edit_id_label',
    );
    const codeListIdButton = within(details).getByRole('button', { name: idButtonLabel });
    await user.click(codeListIdButton);

    const codeListIdInput = within(details).getByRole('textbox', { name: idButtonLabel });
    await user.click(codeListIdInput);
    await user.keyboard(additionalChars);
    await user.tab();

    const expectedNewId = idToChange + additionalChars;
    expect(onUpdateCodeListId).toHaveBeenCalledTimes(1);
    expect(onUpdateCodeListId).toHaveBeenCalledWith(idToChange, expectedNewId);
  });

  it('calls onUpdateCodeList with new code list when code list is changed', async () => {
    const user = userEvent.setup();
    const newValueText = 'newValueText';
    renderCodeListsWithTextResourcesPage();
    const details = getCodeListDetails(codeList1Data.title);
    const codeListFirstItemValue = within(details).getByRole('textbox', {
      name: textMock('code_list_editor.value_item', { number: 1 }),
    });

    await user.type(codeListFirstItemValue, newValueText);
    await user.tab();

    expect(onUpdateCodeList).toHaveBeenCalledTimes(1);
    expect(onUpdateCodeList).toHaveBeenLastCalledWith({
      codeList: expect.arrayContaining([expect.objectContaining({ value: newValueText })]),
      title: codeList1Data.title,
    });
  });

  it('calls onUploadCodeList with the new code list when the user uploads a code list', async () => {
    const user = userEvent.setup();
    renderCodeListsWithTextResourcesPage();
    await uploadCodeList(user, 'test');
    expect(onUploadCodeList).toHaveBeenCalledTimes(1);
    expect(onUploadCodeList).toHaveBeenCalledWith(expect.any(Object));
  });

  it('Renders with text resources in the input fields when given', async () => {
    const user = userEvent.setup();
    renderCodeListsWithTextResourcesPage({ textResources, codeListDataList: codeListDataList });
    const labelField = await openAndGetFirstLabelField(user, codeList1Data.title);
    expect(labelField).toHaveValue(label1ResourceNb.value);
  });

  it('Calls onUpdateTextResource with the new text resource and the default language when a text resource is changed', async () => {
    const user = userEvent.setup();
    const newLabel = 'Ny ledetekst';

    renderCodeListsWithTextResourcesPage({
      textResources,
      codeListDataList,
    });
    const labelField = await openAndGetFirstLabelField(user, codeList1Data.title);
    await user.type(labelField, newLabel);
    await user.tab();

    const expectedLanguage = 'nb';
    const expectedObject: TextResourceWithLanguage = {
      language: expectedLanguage,
      textResource: { ...label1ResourceNb, value: newLabel },
    };
    expect(onUpdateTextResource).toHaveBeenCalledTimes(1);
    expect(onUpdateTextResource).toHaveBeenCalledWith(expectedObject);
  });

  it('Calls onCreateTextResource with the new text resource and the default language when a text resource is added', async () => {
    const user = userEvent.setup();
    const newDescription = 'Ny beskrivelse';

    renderCodeListsWithTextResourcesPage({
      textResources,
      codeListDataList,
    });
    const emptyDescriptionField = await openAndGetFirstDescriptionField(user, codeList2Data.title);
    await user.type(emptyDescriptionField, newDescription);
    await user.tab();

    const expectedLanguage = 'nb';
    const expectedObject: TextResourceWithLanguage = {
      language: expectedLanguage,
      textResource: expect.objectContaining({ value: newDescription }),
    };
    expect(onCreateTextResource).toHaveBeenCalledTimes(1);
    expect(onCreateTextResource).toHaveBeenCalledWith(expectedObject);
  });

  it('Renders with text resources in the input fields of the create dialog when given', async () => {
    const user = userEvent.setup();

    renderCodeListsWithTextResourcesPage({ textResources });
    const dialog = await openCreateDialog(user);
    await addCodeListItem(user, dialog);
    await openSearchModeForFirstLabel(user, dialog);
    await openFirstLabelCombobox(user, dialog);

    expect(await getTextResourceOption(label1ResourceNb)).toBeInTheDocument();
  });

  it('Calls onUpdateTextResource with the new text resource and the default language when a text resource is changed in the create dialog', async () => {
    const user = userEvent.setup();
    const newLabel = 'Ny ledetekst';

    renderCodeListsWithTextResourcesPage({ textResources });
    const dialog = await openCreateDialog(user);
    await addCodeListItem(user, dialog);
    await openSearchModeForFirstLabel(user, dialog);
    await openFirstLabelCombobox(user, dialog);
    await user.click(await getTextResourceOption(label1ResourceNb));
    await openEditModeForFirstLabel(user, dialog);
    await user.type(getFirstLabelField(dialog), newLabel);
    await user.tab();

    const expectedLanguage = 'nb';
    const expectedObject: TextResourceWithLanguage = {
      language: expectedLanguage,
      textResource: { ...label1ResourceNb, value: newLabel },
    };
    expect(onUpdateTextResource).toHaveBeenCalledTimes(1);
    expect(onUpdateTextResource).toHaveBeenCalledWith(expectedObject);
  });

  it('Calls onCreateTextResource with the new text resource and the default language when a text resource is added in the create dialog', async () => {
    const user = userEvent.setup();
    const newLabel = 'Ny ledetekst';

    renderCodeListsWithTextResourcesPage({ textResources });
    const dialog = await openCreateDialog(user);
    await addCodeListItem(user, dialog);
    await user.type(getFirstLabelField(dialog), newLabel);
    await user.tab();

    const expectedLanguage = 'nb';
    const expectedObject: TextResourceWithLanguage = {
      language: expectedLanguage,
      textResource: expect.objectContaining({ value: newLabel }),
    };
    expect(onCreateTextResource).toHaveBeenCalledTimes(1);
    expect(onCreateTextResource).toHaveBeenCalledWith(expectedObject);
  });

  it('renders an info box when no code lists are passed', () => {
    renderCodeListsWithTextResourcesPage({ codeListDataList: [] });
    const alert = screen.getByText(
      textMock('app_content_library.code_lists_with_text_resources.info_box.title'),
    );
    expect(alert).toBeInTheDocument();
  });

  it('does not render an info box when code lists are passed', () => {
    renderCodeListsWithTextResourcesPage();
    const alert = screen.queryByText(
      textMock('app_content_library.code_lists_with_text_resources.info_box.title'),
    );
    expect(alert).not.toBeInTheDocument();
  });

  it('explains why deleting and renaming are locked when the code list usages are unknown', () => {
    renderCodeListsWithTextResourcesPage({
      codeListsUsages: undefined,
      codeListsUsagesUnknown: true,
    });
    const message = screen.getByText(usagesUnknownMessage);
    expect(message).toBeInTheDocument();
  });

  it('does not render the message about unknown usages when the code list usages are known', () => {
    renderCodeListsWithTextResourcesPage();
    const message = screen.queryByText(usagesUnknownMessage);
    expect(message).not.toBeInTheDocument();
  });

  it('does not render the message about unknown usages while the usages are looked up again', () => {
    renderCodeListsWithTextResourcesPage({ codeListsUsagesLoading: true });
    const message = screen.queryByText(usagesUnknownMessage);
    expect(message).not.toBeInTheDocument();
  });
});

const usagesUnknownMessage = textMock(
  'app_content_library.code_lists_with_text_resources.code_list_usages_unknown',
);

const uploadCodeList = async (user: UserEvent, fileName: string): Promise<void> => {
  const fileUploaderButton = screen.getByLabelText(
    textMock('app_content_library.code_lists_with_text_resources.upload_code_list'),
  );
  const file = new File(['test'], `${fileName}.json`, { type: 'application/json' });
  await user.upload(fileUploaderButton, file);
};

const openAndGetFirstLabelField = async (
  user: UserEvent,
  codeListTitle: string,
): Promise<HTMLElement> => {
  await user.click(getCodeListHeading(codeListTitle));
  const details = getCodeListDetails(codeListTitle);
  return getFirstLabelField(details);
};

const getFirstLabelField = (area: HTMLElement): HTMLElement => {
  const labelFieldLabel = textMock('code_list_editor.text_resource.label.value', { number: 1 });
  return within(area).getByRole('textbox', { name: labelFieldLabel });
};

const openAndGetFirstDescriptionField = async (
  user: UserEvent,
  codeListTitle: string,
): Promise<HTMLElement> => {
  await user.click(getCodeListHeading(codeListTitle));
  const details = getCodeListDetails(codeListTitle);
  return getFirstDescriptionField(details);
};

const getFirstDescriptionField = (area: HTMLElement): HTMLElement => {
  const inputLabelKey = 'code_list_editor.text_resource.description.value';
  const descriptionFieldLabel = textMock(inputLabelKey, { number: 1 });
  return within(area).getByRole('textbox', { name: descriptionFieldLabel });
};

const getCodeListDetails = (codeListTitle: string): HTMLElement =>
  screen.getDetailsBySummary(codeListTitle);

const getCodeListHeading = (codeListTitle: string): HTMLElement =>
  screen.getSummaryByText(codeListTitle);

const queryCodeListHeading = (codeListTitle: string): HTMLElement | null =>
  screen.querySummaryByText(codeListTitle);

const renderCodeListsWithTextResourcesPage = (
  props: Partial<CodeListsWithTextResourcesPageProps> = {},
): RenderResult =>
  render(<CodeListsWithTextResourcesPage {...defaultCodeListPageProps} {...props} />);

const openAddCodeListMenu = async (user: UserEvent): Promise<void> => {
  const addButtonLabel = textMock(
    'app_content_library.code_lists_with_text_resources.add_new_code_list',
  );
  await user.click(screen.getByRole('button', { name: addButtonLabel }));
};

const openCreateDialog = async (user: UserEvent): Promise<HTMLElement> => {
  await openAddCodeListMenu(user);
  const createButtonLabel = textMock(
    'app_content_library.code_lists_with_text_resources.create_new_code_list',
  );
  await user.click(screen.getByRole('button', { name: createButtonLabel }));
  return screen.getByRole('dialog');
};

const addCodeListItem = async (user: UserEvent, area: HTMLElement): Promise<void> => {
  const addButtonLabel = textMock('code_list_editor.add_option');
  await user.click(within(area).getByRole('button', { name: addButtonLabel }));
};

const openSearchModeForFirstLabel = async (user: UserEvent, area: HTMLElement): Promise<void> => {
  const radioLabel = textMock('code_list_editor.text_resource.label.search_mode', { number: 1 });
  const radio = within(area).getByRole('radio', { name: radioLabel });
  await user.click(radio);
};

const openEditModeForFirstLabel = async (user: UserEvent, area: HTMLElement): Promise<void> => {
  const radioLabel = textMock('code_list_editor.text_resource.label.edit_mode', { number: 1 });
  const radio = await within(area).findByRole('radio', { name: radioLabel });
  await user.click(radio);
};

const openFirstLabelCombobox = async (user: UserEvent, area: HTMLElement): Promise<void> => {
  const comboboxLabel = textMock('code_list_editor.text_resource.label.select', { number: 1 });
  // Todo: Match the name exactly when https://github.com/digdir/designsystemet/issues/4626 is fixed
  const combobox = within(area).getByRole('combobox', {
    name: (name) => name.startsWith(comboboxLabel),
  });
  await user.click(combobox);
  // The suggestion filters its options by the input content, so it must be cleared
  await user.clear(combobox);
};

const getTextResourceOption = (textResource: TextResource): Promise<HTMLElement> =>
  screen.findByRole('option', { name: retrieveOptionName(textResource) });

const retrieveOptionName = ({ value, id }: TextResource): string => `${value} ${id}`;
