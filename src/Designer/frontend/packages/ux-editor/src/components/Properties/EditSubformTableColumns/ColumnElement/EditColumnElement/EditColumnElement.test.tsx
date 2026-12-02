import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';
import type { MockInstance } from 'vitest';
import { screen } from '@testing-library/react';
import { textMock } from '@designer/testing/mocks/i18nMock';
import userEvent from '@testing-library/user-event';
import { subformLayoutMock } from '../../../../../testing/subformLayoutMock';
import { EditColumnElement, type EditColumnElementProps } from './EditColumnElement';
import { ComponentType } from '@altinn/ux-editor/types/ComponentType';
import { componentMocks } from '@altinn/ux-editor/testing/componentMocks';
import { renderWithProviders } from '../../../../../testing/mocks';
import { createQueryClientMock } from 'app-shared/mocks/queryClientMock';
import { QueryKey } from 'app-shared/types/QueryKey';
import { app, org } from '@designer/testing/testids';
import { convertDataBindingToInternalFormat } from '@altinn/ux-editor/utils/dataModelUtils';
import { getTextResourceId } from '@altinn/ux-editor/utils/textResourceUtils';

const subformComponentMock = componentMocks[ComponentType.Subform];

const defaultProps: EditColumnElementProps = {
  tableColumn: subformComponentMock.tableColumns[0],
  columnNumber: 1,
  onDeleteColumn: vi.fn(),
  onChange: vi.fn(),
  onClose: vi.fn(),
  subformLayout: subformLayoutMock.layoutSetName,
};
const textKeyMock = 'textkeymock1';
const textValueMock = 'textkeymock1';
const { field: addressDataField } = convertDataBindingToInternalFormat(
  '',
  subformLayoutMock.component4.dataModelBindings['address'],
);

describe('EditColumnElementComponentSelect', () => {
  let confirmSpy: MockInstance;
  beforeAll(() => {
    confirmSpy = vi.spyOn(window, 'confirm');
    confirmSpy.mockImplementation(vi.fn(() => true));
  });

  afterAll(() => {
    confirmSpy.mockRestore();
  });

  it('should render combobox with no components message when no components are available', async () => {
    const user = userEvent.setup();
    renderEditColumnElement({}, null);

    const componentSelect = screen.getByLabelText(
      textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    );

    expect(componentSelect).toBeInTheDocument();
    await user.click(componentSelect);
    expect(
      screen.getByText(
        textMock(
          'ux_editor.properties_panel.subform_table_columns.no_components_available_message',
        ),
      ),
    ).toBeInTheDocument();
  });

  it('should not render availability components message when components are available', async () => {
    const user = userEvent.setup();
    renderEditColumnElement();
    const componentSelect = screen.getByLabelText(
      textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    );

    expect(componentSelect).toBeInTheDocument();
    await user.click(componentSelect);
    expect(
      screen.queryByText(
        textMock(
          'ux_editor.properties_panel.subform_table_columns.no_components_available_message',
        ),
      ),
    ).not.toBeVisible();
  });

  it('should render just components with labels and data model bindings', async () => {
    const user = userEvent.setup();
    renderEditColumnElement();
    const componentSelect = screen.getByLabelText(
      textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    );

    expect(componentSelect).toBeInTheDocument();
    await user.click(componentSelect);
    expect(
      screen.getByRole('option', {
        name: new RegExp(`${subformLayoutMock.component1Id}`),
        hidden: true,
      }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('option', {
        name: new RegExp(`${subformLayoutMock.component2Id}`),
      }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByRole('option', {
        name: new RegExp(`${subformLayoutMock.component3Id}`),
      }),
    ).toBeInTheDocument();
  });

  it('should not render multiple data model bindings label when there are not multiple data model bindings', async () => {
    const user = userEvent.setup();
    renderEditColumnElement();
    const componentSelect = screen.getByLabelText(
      textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    );
    expect(componentSelect).toBeInTheDocument();
    await user.click(componentSelect);
    const componentWithSingleBinding = screen.getByRole('option', {
      name: new RegExp(`${subformLayoutMock.component1Id}`),
      hidden: true,
    });
    await user.click(componentWithSingleBinding);
    expect(
      screen.queryByText(
        textMock(
          'ux_editor.properties_panel.subform_table_columns.column_multiple_data_model_bindings_label',
        ),
      ),
    ).not.toBeInTheDocument();
  });

  it('should render multiple data model bindings label when there are multiple data model bindings', async () => {
    const user = userEvent.setup();
    renderEditColumnElement({
      tableColumn: {
        headerContent: getTextResourceId(subformLayoutMock.component4.textResourceBindings.title),
        cellContent: { query: addressDataField },
      },
    });
    const componentSelect = screen.getByLabelText(
      textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    );
    expect(componentSelect).toBeInTheDocument();
    await user.click(componentSelect);
    const componentWithMultipleBindings = screen.getByRole('option', {
      name: new RegExp(`${subformLayoutMock.component4Id}`),
      hidden: true,
    });
    await user.click(componentWithMultipleBindings);
    expect(
      await screen.findByText(
        textMock(
          'ux_editor.properties_panel.subform_table_columns.column_multiple_data_model_bindings_label',
        ),
      ),
    ).toBeInTheDocument();
  });

  it('should only render data model bindings that have a value', async () => {
    const user = userEvent.setup();
    renderEditColumnElement({
      tableColumn: {
        headerContent: getTextResourceId(subformLayoutMock.component4.textResourceBindings.title),
        cellContent: { query: addressDataField },
      },
    });
    const componentSelect = screen.getByLabelText(
      textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    );
    expect(componentSelect).toBeInTheDocument();
    await user.click(componentSelect);

    const componentWitMultipleBindings = screen.getByRole('option', {
      name: new RegExp(`${subformLayoutMock.component4Id}`),
      hidden: true,
    });
    await user.click(componentWitMultipleBindings);

    const dataModelBindingsSelect = await screen.findByRole('combobox', {
      name: /ux_editor\.properties_panel\.subform_table_columns\.column_multiple_data_model_bindings_label/,
    });

    await user.click(dataModelBindingsSelect);

    expect(
      screen.getByRole('option', {
        name: `${textMock('ux_editor.modal_properties_data_model_label.address')} ${subformLayoutMock.component4.dataModelBindings.address.field}`,
        hidden: true,
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('option', {
        name: `${textMock('ux_editor.modal_properties_data_model_label.postPlace')} ${subformLayoutMock.component4.dataModelBindings.postPlace.field}`,
        hidden: true,
      }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('option', {
        name: `${textMock('ux_editor.modal_properties_data_model_label.zipCode')} ${subformLayoutMock.component4.dataModelBindings.zipCode.field}`,
        hidden: true,
      }),
    ).not.toBeInTheDocument();
  });

  it('should call onChange with updated header content on changing text key', async () => {
    const onChangeMock = vi.fn();

    const user = userEvent.setup();
    renderEditColumnElement({
      onChange: onChangeMock,
    });

    await user.click(
      screen.getByRole('button', {
        name: textMock('ux_editor.properties_panel.subform_table_columns.column_title_edit'),
      }),
    );
    await user.click(
      screen.getByRole('tab', {
        name: textMock('ux_editor.text_resource_binding_search'),
      }),
    );
    const textResourcePicker = screen.getByRole('combobox', {
      name: (name) => name.startsWith(textMock('ux_editor.search_text_resources_label')),
    });
    await user.click(textResourcePicker);
    await user.click(screen.getByRole('option', { name: RegExp(textKeyMock) }));
    await user.click(
      screen.getAllByRole('button', {
        name: textMock('general.save'),
      })[0],
    );

    const saveButton = await screen.findByRole('button', { name: textMock('general.save') });
    await user.click(saveButton);

    expect(onChangeMock).toHaveBeenCalledWith(
      expect.objectContaining({
        headerContent: textKeyMock,
      }),
    );
  });

  it('should call onChange with updated query when selecting a simple data model binding and clicking on save button', async () => {
    const user = userEvent.setup();

    const onChangeMock = vi.fn();
    renderEditColumnElement({
      onChange: onChangeMock,
    });

    const componentSelect = screen.getByLabelText(
      textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    );

    await user.click(componentSelect);
    await user.click(
      screen.getByRole('option', {
        name: new RegExp(`${subformLayoutMock.component1Id}`),
        hidden: true,
      }),
    );

    const saveButton = await screen.findByRole('button', { name: textMock('general.save') });
    await user.click(saveButton);

    expect(onChangeMock).toHaveBeenCalledTimes(1);
    expect(onChangeMock).toHaveBeenCalledWith({
      headerContent: subformLayoutMock.component1.textResourceBindings.title,
      cellContent: { query: subformLayoutMock.component1.dataModelBindings.simpleBinding.field },
    });
  });

  it('should render DataModelBindingsCombobox when component has multiple data model bindings', async () => {
    const user = userEvent.setup();
    const onChangeMock = vi.fn();
    renderEditColumnElement({
      tableColumn: {
        headerContent: '',
        cellContent: { query: '' },
      },
      onChange: onChangeMock,
    });
    const componentSelect = screen.getByLabelText(
      textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    );
    await user.click(componentSelect);
    await user.click(
      screen.getByRole('option', {
        name: new RegExp(`${subformLayoutMock.component4Id}`),
        hidden: true,
      }),
    );
    const dataModelBindingsSelect = await screen.findByRole('combobox', {
      name: /ux_editor\.properties_panel\.subform_table_columns\.column_multiple_data_model_bindings_label/,
    });
    await user.click(dataModelBindingsSelect);
    expect(onChangeMock).toHaveBeenCalledTimes(1);
    expect(onChangeMock).toHaveBeenCalledWith({
      headerContent: subformLayoutMock.component4.textResourceBindings.title,
      cellContent: { query: subformLayoutMock.component4.dataModelBindings.address.field },
    });
  });

  it('should show the component chosen for a saved column', () => {
    renderEditColumnElement({
      tableColumn: {
        headerContent: getTextResourceId(subformLayoutMock.component3.textResourceBindings.title),
        cellContent: { query: subformLayoutMock.component3.dataModelBindings.simpleBinding.field },
      },
    });

    expect(
      screen.getByRole('combobox', {
        name: textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
      }),
    ).toHaveValue(subformLayoutMock.component3Id);
  });

  it('should start the field picker on the field of a saved column', () => {
    renderEditColumnElement({
      tableColumn: {
        headerContent: getTextResourceId(subformLayoutMock.component4.textResourceBindings.title),
        cellContent: { query: subformLayoutMock.component4.dataModelBindings.postPlace.field },
      },
    });

    expect(
      screen.getByRole('combobox', {
        name: textMock(
          'ux_editor.properties_panel.subform_table_columns.column_multiple_data_model_bindings_label',
        ),
      }),
    ).toHaveValue('postPlace');
  });

  it('should keep the field of a saved column when the component is cleared', async () => {
    const user = userEvent.setup();
    const onChangeMock = vi.fn();
    renderEditColumnElement({
      tableColumn: {
        headerContent: getTextResourceId(subformLayoutMock.component4.textResourceBindings.title),
        cellContent: { query: subformLayoutMock.component4.dataModelBindings.postPlace.field },
      },
      onChange: onChangeMock,
    });
    const componentPicker = screen.getByRole('combobox', {
      name: textMock('ux_editor.properties_panel.subform_table_columns.choose_component'),
    });
    const [componentClearButton] = screen.getAllByRole('button', {
      name: textMock('general.clear_selection'),
    });

    await user.click(componentClearButton);

    expect(componentPicker).toHaveValue('');
    expect(onChangeMock).not.toHaveBeenCalled();
  });

  it('should keep the field of a saved column when the field is cleared', async () => {
    const user = userEvent.setup();
    const onChangeMock = vi.fn();
    renderEditColumnElement({
      tableColumn: {
        headerContent: getTextResourceId(subformLayoutMock.component4.textResourceBindings.title),
        cellContent: { query: subformLayoutMock.component4.dataModelBindings.postPlace.field },
      },
      onChange: onChangeMock,
    });
    const fieldPicker = screen.getByRole('combobox', {
      name: textMock(
        'ux_editor.properties_panel.subform_table_columns.column_multiple_data_model_bindings_label',
      ),
    });
    const [, fieldClearButton] = screen.getAllByRole('button', {
      name: textMock('general.clear_selection'),
    });

    await user.click(fieldClearButton);

    expect(fieldPicker).toHaveValue('');
    expect(onChangeMock).not.toHaveBeenCalled();
  });
});

const renderEditColumnElement = (
  props: Partial<EditColumnElementProps> = {},
  layoutSet = subformLayoutMock.layoutSet,
) => {
  const queryClient = createQueryClientMock();
  queryClient.setQueryData(
    [QueryKey.FormLayouts, org, app, subformLayoutMock.layoutSetName],
    layoutSet,
  );
  queryClient.setQueryData([QueryKey.TextResources, org, app], {
    nb: [{ id: textKeyMock, value: textValueMock }],
  });
  return renderWithProviders(<EditColumnElement {...defaultProps} {...props} />, {
    queryClient,
  });
};
