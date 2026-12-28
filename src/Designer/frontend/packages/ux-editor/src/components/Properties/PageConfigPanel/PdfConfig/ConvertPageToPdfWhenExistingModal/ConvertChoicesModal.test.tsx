import { describe, expect, it, vi } from 'vitest';
import { createRef } from 'react';
import { formLayoutSettingsMock, renderWithProviders } from '@altinn/ux-editor/testing/mocks';
import { ConvertChoicesModal } from '@altinn/ux-editor/components/Properties/PageConfigPanel/PdfConfig/ConvertPageToPdfWhenExistingModal/ConvertChoicesModal';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { app, org } from '@designer/testing/testids';
import { layoutSet1NameMock } from '@altinn/ux-editor/testing/layoutSetsMock';
import { layout1NameMock, layout2NameMock } from '@altinn/ux-editor/testing/layoutMock';
import userEvent from '@testing-library/user-event';
import { screen, waitFor } from '@testing-library/react';
import type { ILayoutSettings, IPagesSettings } from 'app-shared/types/global';
import type { AppContextProps } from '@altinn/ux-editor/AppContext';
import type { ServicesContextProps } from 'app-shared/contexts/ServicesContext';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { queriesMock } from 'app-shared/mocks/queriesMock';

const selectedLayoutSet = layoutSet1NameMock;
const handleModalActionMock = vi.fn();

describe('ConvertChoicesModal', () => {
  it('converts existing pdf back to formLayout when clicking convert in conversion choices modal', async () => {
    const user = userEvent.setup();
    const pdfLayoutNameMock = 'pdfLayoutNameMock';
    const mutateLayoutSettingsMock = vi.fn();
    await renderConvertChoicesModal(
      { pages: { order: [layout1NameMock], pdfLayoutName: pdfLayoutNameMock } },
      {},
      { saveFormLayoutSettings: mutateLayoutSettingsMock },
    );
    const convertExistingPdfToFormLayout = screen.getByRole('button', {
      name: textMock('ux_editor.page_config_pdf_convert_existing_pdf'),
    });
    await user.click(convertExistingPdfToFormLayout);
    expect(mutateLayoutSettingsMock).toHaveBeenCalledTimes(1);
    expect(mutateLayoutSettingsMock).toHaveBeenCalledWith(org, app, layoutSet1NameMock, {
      pages: { order: [pdfLayoutNameMock], pdfLayoutName: layout1NameMock },
    });
  });

  it.each<[string, IPagesSettings, IPagesSettings]>([
    ['an order', { order: [layout1NameMock, layout2NameMock] }, { order: [layout2NameMock] }],
    [
      'groups',
      { groups: [{ order: [layout1NameMock, layout2NameMock] }] },
      { groups: [{ order: [layout2NameMock] }] },
    ],
  ])(
    'deletes the existing pdf and converts the page to pdf when the pages are in %s',
    async (_, pagesBefore, pagesAfter) => {
      const user = userEvent.setup();
      const pdfLayoutNameMock = 'pdfLayoutNameMock';
      await renderConvertChoicesModal({
        pages: { ...pagesBefore, pdfLayoutName: pdfLayoutNameMock },
      });
      await user.click(getDeleteExistingPdfButton());
      await waitFor(() => expect(queriesMock.saveFormLayoutSettings).toHaveBeenCalledTimes(1));
      expect(queriesMock.saveFormLayoutSettings).toHaveBeenCalledWith(org, app, selectedLayoutSet, {
        pages: { ...pagesAfter, pdfLayoutName: layout1NameMock },
      });
      expect(queriesMock.deletePage).toHaveBeenCalledTimes(1);
      expect(queriesMock.deletePage).toHaveBeenCalledWith(
        org,
        app,
        selectedLayoutSet,
        pdfLayoutNameMock,
      );
    },
  );

  it('keeps the dialog open and saves the layout settings only after the existing pdf is deleted', async () => {
    const user = userEvent.setup();
    let resolveDeletePage: () => void;
    const deletePage = vi.fn(() => new Promise<void>((resolve) => (resolveDeletePage = resolve)));
    await renderConvertChoicesModal(
      { pages: { order: [layout1NameMock], pdfLayoutName: 'pdfLayoutNameMock' } },
      {},
      { deletePage },
    );
    const dialog = screen.getByRole('dialog');
    await user.click(getDeleteExistingPdfButton());
    await waitFor(() => expect(deletePage).toHaveBeenCalledTimes(1));
    expect(queriesMock.saveFormLayoutSettings).not.toHaveBeenCalled();
    expect(dialog).toHaveAttribute('open');

    resolveDeletePage();
    await waitFor(() => expect(queriesMock.saveFormLayoutSettings).toHaveBeenCalledTimes(1));
    expect(dialog).not.toHaveAttribute('open');
  });

  it('closes the dialog and saves nothing when the existing pdf cannot be deleted', async () => {
    const user = userEvent.setup();
    const deletePage = vi.fn(() => Promise.reject(new Error('Not found')));
    await renderConvertChoicesModal(
      { pages: { order: [layout1NameMock], pdfLayoutName: 'pdfLayoutNameMock' } },
      {},
      { deletePage },
    );
    const dialog = screen.getByRole('dialog');
    await user.click(getDeleteExistingPdfButton());
    await waitFor(() => expect(dialog).not.toHaveAttribute('open'));
    expect(queriesMock.saveFormLayoutSettings).not.toHaveBeenCalled();
    expect(handleModalActionMock).not.toHaveBeenCalled();
  });

  it('does not put the deleted pdf back in the pages when the app also lists it there', async () => {
    const user = userEvent.setup();
    const pdfLayoutNameMock = 'pdfLayoutNameMock';
    await renderConvertChoicesModal({
      pages: { order: [layout1NameMock, pdfLayoutNameMock], pdfLayoutName: pdfLayoutNameMock },
    });
    await user.click(getDeleteExistingPdfButton());
    await waitFor(() => expect(queriesMock.saveFormLayoutSettings).toHaveBeenCalledTimes(1));
    expect(queriesMock.saveFormLayoutSettings).toHaveBeenCalledWith(org, app, selectedLayoutSet, {
      pages: { order: [], pdfLayoutName: layout1NameMock },
    });
  });

  it('does not keep a group that only listed the deleted pdf', async () => {
    const user = userEvent.setup();
    const pdfLayoutNameMock = 'pdfLayoutNameMock';
    await renderConvertChoicesModal({
      pages: {
        groups: [{ order: [pdfLayoutNameMock] }, { order: [layout1NameMock, layout2NameMock] }],
        pdfLayoutName: pdfLayoutNameMock,
      },
    });
    await user.click(getDeleteExistingPdfButton());
    await waitFor(() => expect(queriesMock.saveFormLayoutSettings).toHaveBeenCalledTimes(1));
    expect(queriesMock.saveFormLayoutSettings).toHaveBeenCalledWith(org, app, selectedLayoutSet, {
      pages: { groups: [{ order: [layout2NameMock] }], pdfLayoutName: layout1NameMock },
    });
  });

  it('calls handleModalAction when converting existing pdf', async () => {
    const user = userEvent.setup();
    const pdfLayoutNameMock = 'pdfLayoutNameMock';
    await renderConvertChoicesModal({
      pages: { order: [layout1NameMock], pdfLayoutName: pdfLayoutNameMock },
    });
    const convertExistingPdfToFormLayout = screen.getByRole('button', {
      name: textMock('ux_editor.page_config_pdf_convert_existing_pdf'),
    });
    await user.click(convertExistingPdfToFormLayout);
    expect(handleModalActionMock).toHaveBeenCalledTimes(1);
  });

  it('calls handleModalAction when deleting existing pdf', async () => {
    const user = userEvent.setup();
    const pdfLayoutNameMock = 'pdfLayoutNameMock';
    await renderConvertChoicesModal({
      pages: { order: [layout1NameMock], pdfLayoutName: pdfLayoutNameMock },
    });
    await user.click(getDeleteExistingPdfButton());
    await waitFor(() => expect(handleModalActionMock).toHaveBeenCalledTimes(1));
  });
});

const getDeleteExistingPdfButton = (): HTMLButtonElement =>
  screen.getByRole('button', { name: textMock('ux_editor.page_config_pdf_delete_existing_pdf') });

const renderConvertChoicesModal = async (
  layoutSettings: Partial<ILayoutSettings> = {},
  appContextProps: Partial<AppContextProps> = {},
  queries: Partial<ServicesContextProps> = {},
) => {
  const ref = createRef<HTMLDialogElement>();
  const queryClient = createQueryClientMock();
  queryClient.setQueryData([QueryKey.FormLayoutSettings, org, app, selectedLayoutSet], {
    ...formLayoutSettingsMock,
    ...layoutSettings,
  });
  renderWithProviders(<ConvertChoicesModal handleModalAction={handleModalActionMock} ref={ref} />, {
    queries,
    queryClient,
    appContextProps,
  });
  ref.current?.showModal();
  await screen.findByRole('dialog');
};
