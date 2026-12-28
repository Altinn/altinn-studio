import { describe, expect, it, vi } from 'vitest';
import type { Mock } from 'vitest';
import { ConfigContent } from './ConfigContent';
import { render } from '@testing-library/react';
import { textMock } from '@designer/testing/mocks/i18nMock';
import type { BpmnContextProps } from '../../../contexts/BpmnContext';
import { BpmnContext } from '../../../contexts/BpmnContext';
import userEvent from '@testing-library/user-event';
import { BpmnApiContext } from '../../../contexts/BpmnApiContext';
import type { BpmnApiContextProps } from '../../../contexts/BpmnApiContext';
import { type BpmnTaskType } from '../../../types/BpmnTaskType';
import { BpmnConfigPanelFormContextProvider } from '../../../contexts/BpmnConfigPanelContext';
import { getMockBpmnElementForTask, mockBpmnDetails } from '../../../../test/mocks/bpmnDetailsMock';
import {
  mockBpmnApiContextValue,
  mockBpmnContextValue,
} from '../../../../test/mocks/bpmnContextMock';
import { useStudioRecommendedNextActionContext } from '@designer/components';
import { screen, within } from '@designer/ui-test';

const tasks = [
  {
    id: 'task_1',
    businessObject: {
      extensionElements: {
        values: [{ $type: 'altinn:TaskExtension', taskType: 'signing' }],
      },
    },
  },
  {
    id: 'task_2',
    businessObject: {
      extensionElements: {
        values: [{ $type: 'altinn:TaskExtension', taskType: 'signing' }],
      },
    },
  },
];

const createSigningElement = (signatureConfig: object) => ({
  ...mockBpmnDetails.element,
  businessObject: {
    extensionElements: {
      values: [{ $type: 'altinn:TaskExtension', taskType: 'signing', signatureConfig }],
    },
  },
});

vi.mock('../../../utils/bpmnModeler/StudioModeler', () => {
  return {
    StudioModeler: vi.fn().mockImplementation(function () {
      return {
        getElementsByType: vi.fn().mockReturnValue(tasks),
        getAllElementIds: vi.fn().mockReturnValue(tasks.map((task) => task.id)),
      };
    }),
  };
});

(useStudioRecommendedNextActionContext as Mock).mockReturnValue({
  removeAction: vi.fn(),
  addAction: vi.fn(),
  shouldDisplayAction: vi.fn(),
});

vi.mock(
  '@designer/components/src/components/StudioRecommendedNextAction/context/useStudioRecommendedNextActionContext.ts',
  () => ({
    useStudioRecommendedNextActionContext: vi.fn(),
  }),
);

describe('ConfigContent', () => {
  it('should render heading for selected task', () => {
    renderConfigContent();
    expect(
      screen.getByRole('heading', {
        name: textMock('process_editor.configuration_panel_data_task'),
        level: 2,
      }),
    ).toBeInTheDocument();
  });

  it('should render helpText for selected task', async () => {
    const user = userEvent.setup();
    renderConfigContent();

    const helpTextButton = screen.getByRole('button', {
      name: textMock('process_editor.configuration_panel_header_help_text_title'),
    });
    await user.click(helpTextButton);

    expect(
      screen.getByText(textMock('process_editor.configuration_panel_header_help_text_data')),
    ).toBeInTheDocument();
  });

  it('should render EditTaskId component', () => {
    renderConfigContent();

    expect(
      screen.getByRole('button', {
        name: textMock('process_editor.configuration_panel_change_task_id'),
      }),
    ).toBeInTheDocument();
  });

  it.each(['data', 'confirmation', 'feedback', 'signing'])(
    'should render correct header config for each taskType',
    (taskType) => {
      renderConfigContent(
        {},
        {
          bpmnDetails: { ...mockBpmnDetails, taskType: taskType as BpmnTaskType },
        },
      );
      screen.getByRole('heading', {
        name: textMock(`process_editor.configuration_panel_${taskType}_task`),
        level: 2,
      });
      expect(screen.getByText(mockBpmnDetails.id)).toBeInTheDocument();
      expect(screen.getByText(mockBpmnDetails.name)).toBeInTheDocument();
    },
  );

  it.each(['confirmation', 'feedback', 'signing'])(
    'should not render data type selector for task type %s',
    (taskType) => {
      renderConfigContent(
        {},
        {
          bpmnDetails: { ...mockBpmnDetails, taskType: taskType as BpmnTaskType },
        },
      );
      expect(
        screen.queryByRole('button', {
          name: textMock('process_editor.configuration_panel_set_data_model_link'),
        }),
      ).not.toBeInTheDocument();
    },
  );

  it('should render data type selector for task type data', () => {
    renderConfigContent();
    expect(
      screen.queryByRole('button', {
        name: textMock('process_editor.configuration_panel_set_data_model_link'),
      }),
    ).not.toBeInTheDocument();
  });

  it('should display the connected data model as selected by default when data type is connected to task', () => {
    const connectedDataType = mockBpmnApiContextValue.layoutSets[0].dataType;
    renderConfigContent();

    const [dataModelButton] = screen.getAllByRole('button', {
      name: textMock('process_editor.configuration_panel_set_data_model', {
        dataModelName: connectedDataType,
      }),
    });
    expect(within(dataModelButton).getByText(connectedDataType)).toBeInTheDocument();
  });

  it('should render the Policy accordion', async () => {
    renderConfigContent();
    const policyDetails = screen.getDetailsBySummary(
      textMock('process_editor.configuration_panel_policy_title'),
    );
    const user = userEvent.setup();
    await user.click(policyDetails);
    const editPolicyLink = await screen.findByText(
      textMock('process_editor.configuration_panel.edit_policy_open_policy_editor_link'),
    );
    expect(editPolicyLink).toBeInTheDocument();
  });

  it('should render the Design accordion when a task has a connected layoutset', () => {
    renderConfigContent();
    const designDetails = screen.getDetailsBySummary(
      textMock('process_editor.configuration_panel_design_title'),
    );
    expect(designDetails).toBeInTheDocument();
  });

  describe('Default signature validator', () => {
    const runDefaultValidatorLabel = textMock(
      'process_editor.configuration_panel_run_default_validator_label',
    );

    it('shows the validator switch on a signing task', () => {
      renderConfigContent(
        {},
        {
          bpmnDetails: {
            ...mockBpmnDetails,
            taskType: 'signing',
            element: createSigningElement({ dataTypesToSign: [] }),
          },
        },
      );

      expect(screen.getByLabelText(runDefaultValidatorLabel)).toBeInTheDocument();
    });

    it('shows the validator switch on a user controlled signing task', () => {
      renderConfigContent(
        {},
        {
          bpmnDetails: {
            ...mockBpmnDetails,
            taskType: 'signing',
            element: createSigningElement({ signeeProviderId: 'my-provider' }),
          },
        },
      );

      expect(screen.getByLabelText(runDefaultValidatorLabel)).toBeInTheDocument();
    });

    it('does not show the validator switch on a task that is not signing', () => {
      renderConfigContent();

      expect(screen.queryByLabelText(runDefaultValidatorLabel)).not.toBeInTheDocument();
    });
  });

  describe('Correspondence resource', () => {
    const receiptLabel = textMock(
      'process_editor.configuration_panel.correspondence_resource_receipt',
    );
    const userControlledSigningLabel = textMock(
      'process_editor.configuration_panel.correspondence_resource',
    );

    it('shows the receipt field on a signing task', () => {
      renderConfigContent(
        {},
        {
          bpmnDetails: {
            ...mockBpmnDetails,
            taskType: 'signing',
            element: createSigningElement({ dataTypesToSign: [] }),
          },
        },
      );

      expect(screen.getByRole('button', { name: receiptLabel })).toBeInTheDocument();
      expect(
        screen.queryByRole('button', { name: userControlledSigningLabel }),
      ).not.toBeInTheDocument();
    });

    it('shows the field with its user-controlled signing texts on a user-controlled signing task', () => {
      renderConfigContent(
        {},
        {
          bpmnDetails: {
            ...mockBpmnDetails,
            taskType: 'signing',
            element: createSigningElement({ signeeProviderId: 'my-provider' }),
          },
        },
      );

      expect(screen.getByRole('button', { name: userControlledSigningLabel })).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: receiptLabel })).not.toBeInTheDocument();
    });

    it('does not show the field on a task that is not signing', () => {
      renderConfigContent();

      expect(screen.queryByRole('button', { name: receiptLabel })).not.toBeInTheDocument();
      expect(
        screen.queryByRole('button', { name: userControlledSigningLabel }),
      ).not.toBeInTheDocument();
    });
  });

  describe('Unique signature', () => {
    const element = getMockBpmnElementForTask('signing');
    element.businessObject.extensionElements.values[0].signatureConfig.uniqueFromSignaturesInDataTypes =
      { dataTypes: [] };

    it('should not show the unique signature field to first signing task', async () => {
      renderConfigContent(
        {},
        {
          bpmnDetails: {
            ...mockBpmnDetails,
            id: 'task_1',
            taskType: 'signing',
            element,
          },
        },
      );

      expect(
        screen.queryByRole('button', {
          name: textMock(
            'process_editor.configuration_panel_set_unique_from_signatures_in_data_types_link',
          ),
        }),
      ).not.toBeInTheDocument();
    });

    it('should show the unique signature field to other signing tasks', async () => {
      renderConfigContent(
        {},
        {
          bpmnDetails: {
            ...mockBpmnDetails,
            id: 'task_2',
            taskType: 'signing',
            element,
          },
        },
      );

      expect(
        screen.getByRole('button', {
          name: textMock(
            'process_editor.configuration_panel_set_unique_from_signatures_in_data_types_link',
          ),
        }),
      ).toBeInTheDocument();
    });

    it('should show recommended action when task is data and is in recommended action queue', async () => {
      const shouldDisplayAction = vi.fn().mockReturnValue(true);
      (useStudioRecommendedNextActionContext as Mock).mockReturnValue({
        removeAction: vi.fn(),
        addAction: vi.fn(),
        shouldDisplayAction,
      });
      renderConfigContent();

      expect(shouldDisplayAction).toHaveBeenCalledWith(mockBpmnDetails.id);

      expect(
        screen.getByRole('textbox', {
          name: textMock('process_editor.recommended_action.new_name_label'),
        }),
      ).toBeInTheDocument();
    });
  });
});

const renderConfigContent = (
  bpmnApiContextProps: Partial<BpmnApiContextProps> = {},
  rootContextProps: Partial<BpmnContextProps> = {},
) => {
  return render(
    <BpmnApiContext.Provider value={{ ...mockBpmnApiContextValue, ...bpmnApiContextProps }}>
      <BpmnContext.Provider value={{ ...mockBpmnContextValue, ...rootContextProps }}>
        <BpmnConfigPanelFormContextProvider>
          <ConfigContent />
        </BpmnConfigPanelFormContextProvider>
      </BpmnContext.Provider>
    </BpmnApiContext.Provider>,
  );
};
