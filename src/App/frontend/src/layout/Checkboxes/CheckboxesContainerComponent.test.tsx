import { fireEvent, screen, waitFor } from '@testing-library/react';
import { userEvent } from '@testing-library/user-event';
import type { IRawOption } from '@app/layout-contract/generated/common.generated';

import { getFormBootstrapMock } from 'src/__mocks__/getFormBootstrapMock';
import { getFormDataMockForRepGroup } from 'src/__mocks__/getFormDataMockForRepGroup';
import { defaultDataTypeMock } from 'src/__mocks__/getUiConfigMock';
import { FormStore } from 'src/features/form/FormContext';
import { CheckboxContainerComponent } from 'src/layout/Checkboxes/CheckboxesContainerComponent';
import { renderGenericComponentTest } from 'src/test/renderWithProviders';
import type { AppQueries } from 'src/core/queries/types';
import type { RenderGenericComponentTestProps } from 'src/test/renderWithProviders';

const threeOptions: IRawOption[] = [
  {
    label: 'Norway',
    value: 'norway',
  },
  {
    label: 'Sweden',
    value: 'sweden',
  },
  {
    label: 'Denmark',
    value: 'denmark',
  },
];

interface Props extends Partial<RenderGenericComponentTestProps<'Checkboxes'>> {
  options?: IRawOption[];
  formData?: string;
  groupData?: object;
  queries?: Partial<AppQueries>;
}

const render = async ({
  component,
  options,
  formData,
  groupData = getFormDataMockForRepGroup(),
  queries,
}: Props = {}) =>
  await renderGenericComponentTest({
    type: 'Checkboxes',
    renderer: (props) => <CheckboxContainerComponent {...props} />,
    component: {
      optionsId: 'countries',
      dataModelBindings: {
        simpleBinding: { dataType: defaultDataTypeMock, field: 'selectedValues' },
      },
      textResourceBindings: {
        title: 'Land',
      },
      ...component,
    },
    queries: {
      fetchFormBootstrapForInstance: async () =>
        getFormBootstrapMock((obj) => {
          obj.dataModels[defaultDataTypeMock].initialData = formData
            ? { selectedValues: formData, ...groupData }
            : { ...groupData };
        }),
      fetchOptions: () =>
        options
          ? Promise.resolve({ data: options, headers: {} })
          : Promise.reject(new Error('No options provided to render()')),
      ...queries,
    },
  });

const getCheckbox = ({ name, isChecked = false }) =>
  screen.getByRole('checkbox', {
    name,
    checked: isChecked,
  });

describe('CheckboxesContainerComponent', () => {
  it('should call setLeafValue with value of preselectedOptionIndex', async () => {
    const { formDataMethods } = await render({
      component: {
        preselectedOptionIndex: 1,
      },
      options: threeOptions,
    });

    await waitFor(() => {
      expect(formDataMethods.setLeafValue).toHaveBeenCalledWith({
        reference: { field: 'selectedValues', dataType: defaultDataTypeMock },
        newValue: 'sweden',
      });
    });
  });

  it('should not call setLeafValue for preselected item when an item is already set', async () => {
    const { formDataMethods } = await render({
      component: {
        preselectedOptionIndex: 0,
      },
      options: threeOptions,
      formData: 'denmark',
    });

    expect(getCheckbox({ name: 'Norway' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Sweden' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Denmark', isChecked: true })).toBeInTheDocument();
    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
  });

  it('should show several checkboxes as selected based on values in simpleBinding', async () => {
    const { formDataMethods } = await render({
      options: threeOptions,
      formData: 'norway,denmark',
    });

    expect(getCheckbox({ name: 'Norway', isChecked: true })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Sweden' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Denmark', isChecked: true })).toBeInTheDocument();
    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
  });

  it('should not set any as selected when no binding and no preselectedOptionIndex is set', async () => {
    const { formDataMethods } = await render({ options: threeOptions });

    expect(getCheckbox({ name: 'Norway' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Sweden' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Denmark' })).toBeInTheDocument();
    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
  });

  it('should call setLeafValue with updated values when selection changes', async () => {
    const { formDataMethods } = await render({
      options: threeOptions,
      formData: 'norway',
    });
    await waitFor(() => {
      expect(getCheckbox({ name: 'Norway', isChecked: true })).toBeInTheDocument();
    });
    expect(getCheckbox({ name: 'Sweden' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Denmark' })).toBeInTheDocument();

    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
    await userEvent.click(getCheckbox({ name: 'Denmark' }));

    await waitFor(() => {
      expect(formDataMethods.setLeafValue).toHaveBeenCalledWith({
        reference: { field: 'selectedValues', dataType: defaultDataTypeMock },
        newValue: 'norway,denmark',
      });
    });
  });

  it('should select an option with help text when clicking its label', async () => {
    const { formDataMethods } = await render({
      options: [
        {
          label: 'Norway',
          value: 'norway',
          helpText: 'Help text',
        },
      ],
    });
    const checkbox = getCheckbox({ name: /Norway/ });
    const label = document.querySelector(`label[for="${checkbox.id}"]`);

    expect(label).toBeInTheDocument();

    await userEvent.click(label as HTMLLabelElement);

    expect(checkbox).toBeChecked();
    expect(formDataMethods.setLeafValue).toHaveBeenCalledTimes(1);
    expect(formDataMethods.setLeafValue).toHaveBeenLastCalledWith({
      reference: { field: 'selectedValues', dataType: defaultDataTypeMock },
      newValue: 'norway',
    });
  });

  it('should not select an option when clicking its help text button', async () => {
    const { formDataMethods } = await render({
      options: [
        {
          label: 'Norway',
          value: 'norway',
          helpText: 'Help text',
        },
      ],
    });
    const checkbox = getCheckbox({ name: /Norway/ });
    const helpTextButton = screen.getByRole('button', { name: 'Help text' });

    await userEvent.click(helpTextButton);

    expect(helpTextButton).toHaveAttribute('aria-expanded', 'true');
    expect(checkbox).not.toBeChecked();
    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
  });

  it('should call setLeafValue with updated values when deselecting item', async () => {
    const { formDataMethods } = await render({
      options: threeOptions,
      formData: 'norway,denmark',
    });
    await waitFor(() => {
      expect(getCheckbox({ name: 'Norway', isChecked: true })).toBeInTheDocument();
    });
    expect(getCheckbox({ name: 'Sweden' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Denmark', isChecked: true })).toBeInTheDocument();

    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
    await userEvent.click(getCheckbox({ name: 'Denmark', isChecked: true }));

    await waitFor(() => {
      expect(formDataMethods.setLeafValue).toHaveBeenCalledWith({
        reference: { field: 'selectedValues', dataType: defaultDataTypeMock },
        newValue: 'norway',
      });
    });
  });

  it('should not call setLeafValue on blur when the value is unchanged', async () => {
    const { formDataMethods } = await render({
      options: threeOptions,
    });

    expect(getCheckbox({ name: 'Denmark' })).toBeInTheDocument();

    fireEvent.focus(getCheckbox({ name: 'Denmark' }));
    fireEvent.blur(getCheckbox({ name: 'Denmark' }));

    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
  });

  it('should call setLeafValue onBlur with no commas in string when starting with empty string formData', async () => {
    const { formDataMethods } = await render({
      options: threeOptions,
      formData: '',
    });

    expect(getCheckbox({ name: 'Norway' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Sweden' })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Denmark' })).toBeInTheDocument();

    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
    await userEvent.click(getCheckbox({ name: 'Denmark' }));

    await waitFor(() => {
      expect(formDataMethods.setLeafValue).toHaveBeenCalledWith({
        reference: { field: 'selectedValues', dataType: defaultDataTypeMock },
        newValue: 'denmark',
      });
    });
  });

  it('should present replaced label if using data model source and trigger setLeafValue with replaced values', async () => {
    const { formDataMethods } = await render({
      component: {
        optionsId: undefined,
        options: undefined,
        source: {
          group: 'someGroup',
          label: 'option.from.rep.group.label',
          description: 'option.from.rep.group.description',
          helpText: 'option.from.rep.group.helpText',
          value: 'someGroup[{0}].valueField',
        },
      },
    });

    expect(getCheckbox({ name: /The value from the group is: Label for first/ })).toBeInTheDocument();
    expect(getCheckbox({ name: /The value from the group is: Label for second/ })).toBeInTheDocument();
    expect(screen.getByText(/Description: The value from the group is: Label for first/)).toBeInTheDocument();
    expect(screen.getByText(/Description: The value from the group is: Label for second/)).toBeInTheDocument();

    await userEvent.click(
      screen.getByRole('button', { name: /Help Text: The value from the group is: Label for first/ }),
    );
    expect(
      screen.getByRole('button', { name: /Help Text: The value from the group is: Label for first/ }),
    ).toHaveAttribute('aria-expanded', 'true');

    await userEvent.click(
      screen.getByRole('button', { name: /Help Text: The value from the group is: Label for second/ }),
    );
    expect(
      screen.getByRole('button', { name: /Help Text: The value from the group is: Label for second/ }),
    ).toHaveAttribute('aria-expanded', 'true');

    expect(formDataMethods.setLeafValue).not.toHaveBeenCalled();
    await userEvent.click(getCheckbox({ name: /The value from the group is: Label for second/ }));

    await waitFor(() => {
      expect(formDataMethods.setLeafValue).toHaveBeenCalledWith({
        reference: { field: 'selectedValues', dataType: defaultDataTypeMock },
        newValue: 'Value for second',
      });
    });
  });

  it('required validation should show for simpleBinding', async () => {
    await render({
      component: {
        showValidations: ['Required'],
        required: true,
        dataModelBindings: {
          simpleBinding: { dataType: defaultDataTypeMock, field: 'value' },
          label: { dataType: defaultDataTypeMock, field: 'label' },
          metadata: { dataType: defaultDataTypeMock, field: 'metadata' },
        },
      },
      options: [],
      queries: { fetchFormData: () => Promise.resolve({ simpleBinding: '', label: '', metadata: '' }) },
    });

    expect(screen.getAllByRole('listitem')).toHaveLength(1);
    expect(screen.getByRole('listitem')).toHaveTextContent('Du må fylle ut land');
  });

  it('required validation should not show when values are selected and labels are stored in an array', async () => {
    await render({
      component: {
        showValidations: ['Required'],
        required: true,
        dataModelBindings: {
          simpleBinding: { dataType: defaultDataTypeMock, field: 'value' },
          label: { dataType: defaultDataTypeMock, field: 'label' },
        },
      },
      options: [
        { value: 'norway', label: 'Norway' },
        { value: 'sweden', label: 'Sweden' },
      ],
      queries: {
        fetchFormBootstrapForInstance: async () =>
          getFormBootstrapMock((obj) => {
            obj.dataModels[defaultDataTypeMock].initialData = { value: 'norway,sweden', label: ['Norway', 'Sweden'] };
          }),
      },
    });

    expect(getCheckbox({ name: 'Norway', isChecked: true })).toBeInTheDocument();
    expect(getCheckbox({ name: 'Sweden', isChecked: true })).toBeInTheDocument();
    expect(screen.queryByText('Du må fylle ut land')).not.toBeInTheDocument();
  });

  it('required validation should show for group', async () => {
    await render({
      component: {
        showValidations: ['Required'],
        required: true,
        dataModelBindings: {
          simpleBinding: { dataType: defaultDataTypeMock, field: 'group.value' },
          group: { dataType: defaultDataTypeMock, field: 'group' },
        },
        deletionStrategy: 'hard',
      },
      options: [],
      queries: { fetchFormData: () => Promise.resolve({ simpleBinding: '', group: [] }) },
    });

    expect(screen.getAllByRole('listitem')).toHaveLength(1);
    expect(screen.getByRole('listitem')).toHaveTextContent('Du må fylle ut land');
  });

  it('should keep group values checked when another field in the row has invalid data', async () => {
    function SetArea({ value }: { value: string }) {
      const setLeafValue = FormStore.data.useSetLeafValue();
      return (
        <button
          onClick={() =>
            setLeafValue({ reference: { dataType: defaultDataTypeMock, field: 'group[0].area' }, newValue: value })
          }
        >
          {`Set area ${value}`}
        </button>
      );
    }

    await renderGenericComponentTest({
      type: 'Checkboxes',
      renderer: (props) => (
        <>
          <SetArea value='4.' />
          <SetArea value='4.5' />
          <CheckboxContainerComponent {...props} />
        </>
      ),
      component: {
        optionsId: 'countries',
        dataModelBindings: {
          group: { dataType: defaultDataTypeMock, field: 'group' },
          checked: { dataType: defaultDataTypeMock, field: 'group.checked' },
          simpleBinding: { dataType: defaultDataTypeMock, field: 'group.value' },
        },
        deletionStrategy: 'soft',
        textResourceBindings: { title: 'Land' },
      },
      queries: {
        fetchFormBootstrapForInstance: async () =>
          getFormBootstrapMock((obj) => {
            obj.dataModels[defaultDataTypeMock].schema = {
              type: 'object',
              properties: {
                group: {
                  type: 'array',
                  items: {
                    type: 'object',
                    properties: {
                      altinnRowId: { type: 'string' },
                      checked: { type: 'boolean' },
                      value: { type: 'string' },
                      area: { type: 'number' },
                    },
                  },
                },
              },
            };
            obj.dataModels[defaultDataTypeMock].initialData = {
              group: [
                { altinnRowId: 'row-1', checked: true, value: 'norway' },
                { altinnRowId: 'row-2', checked: true, value: 'sweden' },
              ],
            };
          }),
        fetchOptions: () => Promise.resolve({ data: threeOptions, headers: {} }),
      },
    });

    const expectChecked = () => {
      expect(getCheckbox({ name: 'Norway', isChecked: true })).toBeInTheDocument();
      expect(getCheckbox({ name: 'Sweden', isChecked: true })).toBeInTheDocument();
      expect(getCheckbox({ name: 'Denmark', isChecked: false })).toBeInTheDocument();
    };
    const setArea = (value: string) => fireEvent.click(screen.getByRole('button', { name: `Set area ${value}` }));

    expectChecked();

    // A partially typed number cannot be stored in the data model, so it is kept as invalid data
    setArea('4.');
    expectChecked();

    // The value is valid again, but an empty leftover structure may still exist in the invalid data
    setArea('4.5');
    expectChecked();
  });
});
