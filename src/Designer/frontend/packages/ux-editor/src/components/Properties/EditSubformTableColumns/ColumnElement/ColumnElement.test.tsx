import { describe, expect, it, vi } from 'vitest';
import { screen } from '@testing-library/react';
import { ColumnElement, type ColumnElementProps } from './ColumnElement';
import { textMock } from '@designer/testing/mocks/i18nMock';
import { renderWithProviders } from '../../../../testing/mocks';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { queriesMock } from 'app-shared/mocks/queriesMock';
import userEvent from '@testing-library/user-event';
import type { TableColumn } from '../types/TableColumn';
import { layoutSet3SubformNameMock } from '../../../../testing/layoutSetsMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { app, org } from '@designer/testing/testids';
import { subformLayoutMock } from '../../../../testing/subformLayoutMock';
import { convertDataBindingToInternalFormat } from '@altinn/ux-editor/utils/dataModelUtils';
import { getTextResourceId } from '@altinn/ux-editor/utils/textResourceUtils';

const headerContentMock: string = 'Header';
const cellContentQueryMock: string = 'Query';
const cellContentDefaultMock: string = 'Default';
const columnNumberMock: number = 1;
const addressDataField = convertDataBindingToInternalFormat(
  '',
  subformLayoutMock.component4.dataModelBindings['address'],
).field;

const mockTableColumn: TableColumn = {
  headerContent: headerContentMock,
  cellContent: {
    query: cellContentQueryMock,
    default: cellContentDefaultMock,
  },
};

const defaultProps: ColumnElementProps = {
  tableColumn: mockTableColumn,
  columnNumber: columnNumberMock,
  isInitialOpenForEdit: false,
  onDeleteColumn: vi.fn(),
  onChange: vi.fn(),
  subformLayout: layoutSet3SubformNameMock,
};

describe('ColumnElement', () => {
  it('should call onChange with component values when selecting another component', async () => {
    const onChangeMock = vi.fn();

    const user = userEvent.setup();
    renderColumnElement({
      onChange: onChangeMock,
      tableColumn: {
        headerContent: getTextResourceId(subformLayoutMock.component4.textResourceBindings.title),
        cellContent: { query: addressDataField },
      },
    });

    const editButton = screen.getByRole('button', {
      name: /ux_editor.properties_panel.subform_table_columns.column_header/,
    });
    await user.click(editButton);

    await user.click(getComponentSelectCombobox());
    await user.click(
      screen.getByRole('option', { name: new RegExp(`${subformLayoutMock.component1Id}`) }),
    );

    const saveButton = await screen.findByRole('button', { name: textMock('general.save') });
    await user.click(saveButton);

    expect(onChangeMock).toHaveBeenCalledWith({
      ...mockTableColumn,
      cellContent: {
        query: subformLayoutMock.component1.dataModelBindings.simpleBinding.field,
      },
      headerContent: subformLayoutMock.component1.textResourceBindings.title,
    });
  });

  it('should render combobox with description', async () => {
    const user = userEvent.setup();
    renderColumnElement();

    const editButton = screen.getByRole('button', {
      name: /ux_editor.properties_panel.subform_table_columns.column_header/,
    });
    await user.click(editButton);

    expect(getComponentSelectCombobox()).toBeInTheDocument();
  });

  it('should call onDeleteColumn when delete button is clicked', async () => {
    const onDeleteColumnMock = vi.fn();

    const user = userEvent.setup();
    renderColumnElement({
      onDeleteColumn: onDeleteColumnMock,
    });

    const editButton = screen.getByRole('button', {
      name: /ux_editor.properties_panel.subform_table_columns.column_header/,
    });
    await user.click(editButton);
    const deleteButton = screen.getByRole('button', {
      name: textMock('general.delete'),
    });
    await user.click(deleteButton);

    expect(onDeleteColumnMock).toHaveBeenCalledTimes(1);
  });
});

const getComponentSelectCombobox = () =>
  screen.getByRole('combobox', {
    name: /ux_editor\.properties_panel\.subform_table_columns\.choose_component/,
  });

const renderColumnElement = (props: Partial<ColumnElementProps> = {}) => {
  const queryClient = createQueryClientMock();
  queryClient.setQueryData(
    [QueryKey.FormLayouts, org, app, layoutSet3SubformNameMock],
    subformLayoutMock.layoutSet,
  );

  return renderWithProviders(<ColumnElement {...defaultProps} {...props} />, {
    ...queriesMock,
    queryClient,
  });
};
